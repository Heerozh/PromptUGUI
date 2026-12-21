using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using PromptUGUI.Application;
using PromptUGUI.IR;
using PromptUGUI.Parser;
using PromptUGUI.Registry;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.U2D;

namespace PromptUGUI.Editor
{
    [NoAutoStaticsCleanup]
    public static class SpriteAtlasSyncer
    {
        private const string DynamicMarker = "{{";
        private const string ProgressTitle = "PromptUGUI Sprite Sync";

        /// <summary>(setName, iconName) pairs found across all .ui.xml in the project.
        /// Two passes: (A) build the Template Param-flow map across all docs — which Params
        /// reach a sprite attribute, in the Template's own body or passed on through other
        /// Templates — and (B) walk each doc collecting literal sprite refs plus the values that
        /// Template invocations and Param defaults feed into those Params.</summary>
        /// <param name="showProgress">When true, drives a cancelable progress bar; throws
        /// <see cref="OperationCanceledException"/> if the user cancels.</param>
        public static HashSet<(string set, string name)> ScanXmlReferences(
            bool showProgress = false)
        {
            var refs = new HashSet<(string, string)>();
            var parsed = new List<(string path, UIDocument doc)>();
            var registry = UI.Registry;

            var guids = AssetDatabase.FindAssets("t:TextAsset");
            for (var i = 0; i < guids.Length; i++)
            {
                var guid = guids[i];
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".ui.xml", StringComparison.Ordinal))
                {
                    // Common foot-gun: PromptUGUI doc named `.xml` (single suffix)
                    // is silently skipped by the .ui.xml filter, so any Template /
                    // <Icon> in it never makes it into Pass A / Pass B. Sniff root
                    // element; if it's <PromptUGUI>, warn so the author renames.
                    if (path.EndsWith(".xml", StringComparison.Ordinal))
                        WarnIfMisnamedPromptUGUIDoc(path);
                    continue;
                }
                if (showProgress &&
                    EditorUtility.DisplayCancelableProgressBar(
                        ProgressTitle,
                        $"Scanning XML references ({i + 1}/{guids.Length}): {path}",
                        (float)i / Mathf.Max(1, guids.Length)))
                {
                    throw new OperationCanceledException();
                }
                string text;
                try { text = File.ReadAllText(path); }
                catch (IOException ex)
                {
                    Debug.LogWarning($"[SpriteSync] cannot read {path}: {ex.Message}");
                    continue;
                }
                UIDocument doc;
                try { doc = UIDocumentParser.Parse(text); }
                catch (ParseException ex)
                {
                    Debug.LogWarning($"[SpriteSync] skipping malformed {path}: {ex.Message}");
                    continue;
                }
                parsed.Add((path, doc));
            }

            // Pass A: cross-doc Template Param-flow map.
            // Templates may live in commons (one file) and be invoked in screens (another).
            // Key by Template local name only — Imports' `as` alias propagates only at
            // expansion time, but the Param-flow shape is identical regardless of alias.
            var templates = new List<(string path, TemplateDef tpl)>();
            foreach (var (path, doc) in parsed)
                foreach (var tpl in doc.Templates.Values)
                    if (tpl.Body != null) templates.Add((path, tpl));
            var flows = new FlowMap();
            foreach (var (path, tpl) in templates)
                AnalyzeNode(tpl.Body, flows, path, tpl.Name, registry);
            FollowForwardedParams(templates, flows);

            // Pass B: literal sprite refs + Template-Param-driven refs.
            foreach (var (path, doc) in parsed)
            {
                foreach (var screen in doc.Screens)
                    CollectFromNode(screen.Root, refs, flows, path, registry, inTemplate: false);
                foreach (var tpl in doc.Templates.Values)
                {
                    if (tpl.Body == null) continue;
                    CollectFromNode(tpl.Body, refs, flows, path, registry, inTemplate: true);
                    CollectFromParamDefaults(tpl, refs, flows, path);
                }
            }
            return refs;
        }

        // XmlReaderSettings shared across calls — Closing it after each use is fine,
        // settings are immutable. Comments / whitespace / processing instructions are
        // skipped so we land on the first real Element node and stop.
        private static readonly XmlReaderSettings MisnamedSniffSettings = new()
        {
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
            DtdProcessing = DtdProcessing.Ignore,
        };

        private static void WarnIfMisnamedPromptUGUIDoc(string path)
        {
            try
            {
                using var reader = XmlReader.Create(path, MisnamedSniffSettings);
                while (reader.Read())
                {
                    if (reader.NodeType != XmlNodeType.Element) continue;
                    if (reader.Name == "PromptUGUI")
                    {
                        Debug.LogWarning(
                            $"[SpriteSync] '{path}' looks like a PromptUGUI document but is " +
                            $"named '.xml' (single suffix). Sprite sync only scans '.ui.xml' " +
                            $"files, so any <Icon>/sprite= refs in this file (including any " +
                            $"Template body that's invoked elsewhere) will be missed. " +
                            $"Rename to '.ui.xml'.");
                    }
                    return; // first element decides; stop reading either way
                }
            }
            catch (XmlException) { /* not valid XML — silently ignore */ }
            catch (IOException) { /* unreadable — silently ignore */ }
        }

        // How a Param's value ends up in a sprite attribute. LiteralSet non-null: as the
        // icon-name half after that literal set (`set:{{param}}`), so a value passed in is just
        // the name. Null: as the whole attribute (`{{param}}`), so a value is a full `set:icon`.
        private readonly struct IconParamFlow : IEquatable<IconParamFlow>
        {
            public readonly string LiteralSet;
            public IconParamFlow(string literalSet) { LiteralSet = literalSet; }

            public bool Equals(IconParamFlow other) =>
                string.Equals(LiteralSet, other.LiteralSet, StringComparison.Ordinal);
            public override bool Equals(object obj) => obj is IconParamFlow other && Equals(other);
            public override int GetHashCode() =>
                LiteralSet == null ? 0 : StringComparer.Ordinal.GetHashCode(LiteralSet);
        }

        /// <summary>Template local name → Param name → every way that Param reaches a sprite
        /// attribute. One Param can reach several (two sprite attributes, or two Templates it is
        /// passed on to), so each Param keeps a set of flows rather than one.</summary>
        private sealed class FlowMap
        {
            private readonly Dictionary<string, Dictionary<string, HashSet<IconParamFlow>>> _byTemplate =
                new(StringComparer.Ordinal);

            /// <summary>Records the flow; false when the Param had it already.</summary>
            public bool Add(string template, string param, IconParamFlow flow)
            {
                if (!_byTemplate.TryGetValue(template, out var byParam))
                {
                    byParam = new Dictionary<string, HashSet<IconParamFlow>>(StringComparer.Ordinal);
                    _byTemplate[template] = byParam;
                }
                if (!byParam.TryGetValue(param, out var set))
                {
                    set = new HashSet<IconParamFlow>();
                    byParam[param] = set;
                }
                return set.Add(flow);
            }

            /// <summary>The flows of <paramref name="template"/>'s Params, or null when none of
            /// them reaches a sprite.</summary>
            public Dictionary<string, HashSet<IconParamFlow>> Of(string template) =>
                _byTemplate.TryGetValue(template, out var byParam) ? byParam : null;
        }

        private static readonly Regex FullPlaceholder =
            new(@"^\{\{\s*([A-Za-z_][A-Za-z0-9_]*)\s*\}\}$", RegexOptions.Compiled);
        private static readonly Regex PartialPlaceholder =
            new(@"^([A-Za-z0-9_\-]+):\{\{\s*([A-Za-z_][A-Za-z0-9_]*)\s*\}\}$",
                RegexOptions.Compiled);

        private static void AnalyzeNode(ElementNode node, FlowMap flows,
                                    string path, string tplName,
                                    ControlRegistry registry)
        {
            if (node == null) return;
            // Sprite-bearing attribute names for this tag come from
            // [UIAttr(IsSprite = true)] metadata via the registry; namespaced /
            // unregistered tags (custom controls not registered at Editor scan time)
            // fall back to the conventional "sprite" attribute name for back-compat.
            foreach (var attrName in SpriteAttrsFor(node, registry))
            {
                if (node.Attributes.TryGetValue(attrName, out var v))
                    TryAddFlow(v, flows, path, tplName, node.Tag, attrName);
                if (node.VariantOverrides.TryGetValue(attrName, out var list))
                    foreach (var (_, vv) in list)
                        TryAddFlow(vv, flows, path, tplName, node.Tag, attrName);
            }

            foreach (var c in node.Children) AnalyzeNode(c, flows, path, tplName, registry);
        }

        private static void TryAddFlow(string value, FlowMap flows,
                                string path, string tplName,
                                string elementTag, string attrName)
        {
            if (string.IsNullOrEmpty(value)) return;
            if (!value.Contains(DynamicMarker)) return; // literal — no flow

            var m = FullPlaceholder.Match(value);
            if (m.Success)
            {
                flows.Add(tplName, m.Groups[1].Value, new IconParamFlow(null));
                return;
            }
            m = PartialPlaceholder.Match(value);
            if (m.Success)
            {
                flows.Add(tplName, m.Groups[2].Value, new IconParamFlow(m.Groups[1].Value));
                return;
            }
            Debug.LogWarning(
                $"[SpriteSync] {path}: <Template name='{tplName}'>: <{elementTag} {attrName}='{value}'> " +
                "uses a non-trivial substitution; only `{{x}}` and `set:{{x}}` are " +
                "statically analyzable. List candidates in SpriteSet.alwaysInclude.");
        }

        /// <summary>
        /// Adds the flows a Template gets by passing its own Params on to another Template:
        /// <c>&lt;Inner icon="{{x}}"/&gt;</c> gives <c>x</c> every flow of Inner's <c>icon</c>, and
        /// <c>&lt;Inner icon="set:{{x}}"/&gt;</c> makes <c>x</c> the name half after <c>set</c>
        /// where Inner uses <c>icon</c> as a whole <c>set:icon</c>. Repeated until nothing new
        /// turns up, so a chain of any length resolves whatever order the Templates were read in.
        /// Any other placeholder passed to a Param that reaches a sprite is warned about, once.
        /// </summary>
        private static void FollowForwardedParams(List<(string path, TemplateDef tpl)> templates,
                                                  FlowMap flows)
        {
            var warnings = new List<string>();
            var warned = new HashSet<string>(StringComparer.Ordinal);
            bool grew;
            do
            {
                grew = false;
                foreach (var (path, tpl) in templates)
                    grew |= ForwardFrom(tpl.Body, tpl.Name, path, flows, warnings, warned);
            } while (grew);
            foreach (var w in warnings) Debug.LogWarning(w);
        }

        private static bool ForwardFrom(ElementNode node, string tplName, string path,
                                        FlowMap flows, List<string> warnings, HashSet<string> warned)
        {
            if (node == null) return false;
            var grew = false;
            var inner = flows.Of(node.Tag);
            if (inner != null)
            {
                // Copies: a Template that invokes itself adds to the very sets read here.
                foreach (var (param, innerFlows) in inner.ToArray())
                {
                    if (!node.Attributes.TryGetValue(param, out var arg) ||
                        string.IsNullOrEmpty(arg) || !arg.Contains(DynamicMarker))
                        continue;
                    var whole = FullPlaceholder.Match(arg);
                    var half = PartialPlaceholder.Match(arg);
                    foreach (var flow in innerFlows.ToArray())
                    {
                        if (whole.Success)
                        {
                            grew |= flows.Add(tplName, whole.Groups[1].Value, flow);
                        }
                        else if (half.Success && flow.LiteralSet == null)
                        {
                            grew |= flows.Add(tplName, half.Groups[2].Value,
                                              new IconParamFlow(half.Groups[1].Value));
                        }
                        else
                        {
                            var warning =
                                $"[SpriteSync] {path}: <Template name='{tplName}'>: <{node.Tag} {param}='{arg}'> " +
                                "passes a placeholder on in a form the syncer cannot follow; it follows " +
                                "`{{x}}`, and `set:{{x}}` into a Param used as a whole `set:icon`. " +
                                "List final values in SpriteSet.alwaysInclude.";
                            if (warned.Add(warning)) warnings.Add(warning);
                        }
                    }
                }
            }
            foreach (var c in node.Children)
                grew |= ForwardFrom(c, tplName, path, flows, warnings, warned);
            return grew;
        }

        /// <param name="inTemplate">The node is in a Template body. There every placeholder
        /// is one of the Template's Params, which Pass A has followed to the values passed in
        /// (or warned it cannot), so it is skipped without a word; anywhere else there is no
        /// Param to follow, and it is warned about.</param>
        private static void CollectFromNode(ElementNode node,
                                    HashSet<(string, string)> refs,
                                    FlowMap flows,
                                    string path,
                                    ControlRegistry registry,
                                    bool inTemplate)
        {
            if (node == null) return;

            // Template invocations: resolve invocation args via Param flows. Flows are keyed
            // by local name only, so namespaced invocations (<lib.Themed .../>) also resolve
            // here. Both paths can fire — invocation args feed flow-driven refs, and a stray
            // literal sprite= on the same node feeds the registry-driven path below; refs is
            // a set so duplicates collapse.
            var byParam = flows.Of(node.Tag);
            if (byParam != null)
            {
                foreach (var (paramName, paramFlows) in byParam)
                {
                    if (!node.Attributes.TryGetValue(paramName, out var arg) ||
                        string.IsNullOrEmpty(arg))
                        continue;
                    if (arg.Contains(DynamicMarker))
                    {
                        if (!inTemplate)
                            Debug.LogWarning(
                                $"[SpriteSync] {path}: <{node.Tag} {paramName}='{arg}'>: arg is a " +
                                "placeholder outside any Template; cannot analyze. List final " +
                                "values in SpriteSet.alwaysInclude.");
                        continue;
                    }
                    foreach (var flow in paramFlows)
                        CollectFromTemplateArg(arg, flow, refs, path, node.Tag, paramName);
                }
            }

            // Sprite-bearing attribute names come from [UIAttr(IsSprite = true)] metadata
            // via the registry — covers Image / Btn / Toggle / Slider / Dropdown /
            // ScrollList / InputField (sprite=), Icon (name=), Progress (fill / bg /
            // frame / mask =), plus any future control. Namespaced or unregistered tags
            // (custom controls not registered at Editor scan time) fall back to the
            // conventional "sprite" attribute name for back-compat. Bare paths (no colon)
            // are Resources.Load — CollectFromAttr returns early.
            foreach (var attrName in SpriteAttrsFor(node, registry))
            {
                if (node.Attributes.TryGetValue(attrName, out var v))
                    CollectFromAttr(v, refs, path, node.Tag, attrName, inTemplate);
                if (node.VariantOverrides.TryGetValue(attrName, out var list))
                    foreach (var (_, vv) in list)
                        CollectFromAttr(vv, refs, path, node.Tag, attrName, inTemplate);
            }

            foreach (var c in node.Children)
                CollectFromNode(c, refs, flows, path, registry, inTemplate);
        }

        // A Param default counts as an invocation arg at the definition site, so a bare
        // `<MyIcon/>` invocation — or a Template defined but never invoked — still packs its
        // default icon. Each Template uses its own defaults, even when another Template shares
        // its local name (and so its flows).
        private static void CollectFromParamDefaults(TemplateDef tpl,
                                    HashSet<(string, string)> refs, FlowMap flows, string path)
        {
            var byParam = flows.Of(tpl.Name);
            if (byParam == null) return;
            foreach (var p in tpl.Params)
            {
                if (string.IsNullOrEmpty(p.DefaultValue) ||
                    !byParam.TryGetValue(p.Name, out var paramFlows))
                    continue;
                if (p.DefaultValue.Contains(DynamicMarker))
                {
                    Debug.LogWarning(
                        $"[SpriteSync] {path}: <Template name='{tpl.Name}'>: <Param name='{p.Name}' " +
                        $"default='{p.DefaultValue}'>: the default is itself a placeholder; cannot " +
                        "analyze. List final values in SpriteSet.alwaysInclude.");
                    continue;
                }
                foreach (var flow in paramFlows)
                    CollectFromTemplateArg(p.DefaultValue, flow, refs, path, tpl.Name, p.Name);
            }
        }

        // Per-tag sprite attribute names, taken from [UIAttr(IsSprite = true)] via the
        // registry. Namespaced tags (always Templates via Imports) and unregistered tags
        // (custom controls not registered at Editor scan time) fall back to the literal
        // "sprite" attribute, preserving back-compat.
        private static readonly string[] FallbackSpriteAttrs = { "sprite" };

        private static IReadOnlyCollection<string> SpriteAttrsFor(
            ElementNode node, ControlRegistry registry)
        {
            if (node.Namespace == null && registry != null && registry.Has(node.Tag))
                return registry.Resolve(node.Tag).Meta.SpriteAttrs;
            return FallbackSpriteAttrs;
        }

        // `value` holds no placeholder: the callers deal with those, each in its own words.
        private static void CollectFromTemplateArg(string value, IconParamFlow flow,
                                            HashSet<(string, string)> refs, string path,
                                            string tplName, string paramName)
        {
            if (string.IsNullOrEmpty(value)) return;
            if (flow.LiteralSet == null)
            {
                var colon = value.IndexOf(':');
                if (colon <= 0 || colon == value.Length - 1)
                {
                    Debug.LogWarning(
                        $"[SpriteSync] {path}: <{tplName} {paramName}='{value}'>: " +
                        $"expected 'set:icon' form; ignoring.");
                    return;
                }
                refs.Add((value.Substring(0, colon), value.Substring(colon + 1)));
            }
            else
            {
                refs.Add((flow.LiteralSet, value));
            }
        }

        private static void CollectFromAttr(string value,
                                    HashSet<(string, string)> refs, string path,
                                    string elementTag, string attrName, bool inTemplate)
        {
            if (string.IsNullOrEmpty(value)) return;
            var colon = value.IndexOf(':');
            if (colon <= 0 || colon == value.Length - 1) return;
            // A Template's Params: Pass A has followed them, or warned (see CollectFromNode).
            if (inTemplate && value.Contains(DynamicMarker)) return;
            var ns = value.Substring(0, colon);
            var name = value.Substring(colon + 1);
            if (ns.Contains(DynamicMarker))
            {
                Debug.LogWarning(
                    $"[SpriteSync] {path}: <{elementTag} {attrName}='{value}'>: dynamic namespace " +
                    $"({DynamicMarker}...) is not analyzable; skipping");
                return;
            }
            if (name.Contains(DynamicMarker))
            {
                Debug.LogWarning(
                    $"[SpriteSync] {path}: <{elementTag} {attrName}='{value}'>: dynamic name " +
                    $"({DynamicMarker}...); list candidates in SpriteSet.alwaysInclude");
                return;
            }
            refs.Add((ns, name));
        }

        /// <summary>Cheap recursive count of sprite source assets (any Unity-recognized
        /// texture format + Aseprite single-sprite files) under a folder. No asset
        /// loading, no path resolution, no importer mutation — safe to call from
        /// OnInspectorGUI.</summary>
        public static int CountSpriteSources(string folderAssetPath)
        {
            if (string.IsNullOrEmpty(folderAssetPath)) return 0;
            if (!AssetDatabase.IsValidFolder(folderAssetPath)) return 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var folders = new[] { folderAssetPath };
            foreach (var g in AssetDatabase.FindAssets("t:Texture2D", folders)) seen.Add(g);
            foreach (var g in AssetDatabase.FindAssets("t:Sprite", folders)) seen.Add(g);
            return seen.Count;
        }

        /// <summary>每个 sprite source 一个 entry，pathKey = sourceFolder 下的相对路径（'/' 分隔、
        /// 去扩展名）。Root file 的 pathKey 等于裸文件名；子目录文件形如 "UI/heart"。
        /// 不再 first-wins —— 同名 sprite source 在不同子目录下都会各自出现，由 <see cref="SyncAll"/>
        /// 决定如何引用（路径形 vs. 裸名别名）。Triggers sprite reimport on first encounter.
        /// </summary>
        /// <param name="progressLabel">When non-null, drives a cancelable progress bar
        /// and throws <see cref="OperationCanceledException"/> if the user cancels.</param>
        public static List<(string pathKey, Sprite sprite)> EnumerateSpriteSources(
            string folderAssetPath, string progressLabel = null,
            HashSet<Sprite> tiledOut = null)
        {
            var result = new List<(string, Sprite)>();
            if (string.IsNullOrEmpty(folderAssetPath)) return result;
            if (!AssetDatabase.IsValidFolder(folderAssetPath))
            {
                Debug.LogError($"[SpriteSync] not a folder: '{folderAssetPath}'");
                return result;
            }

            var paths = EnumerateSpriteSourceGuids(folderAssetPath);
            var folderPrefix = folderAssetPath.EndsWith("/")
                ? folderAssetPath
                : folderAssetPath + "/";
            for (var i = 0; i < paths.Length; i++)
            {
                var assetPath = paths[i];
                if (progressLabel != null &&
                    EditorUtility.DisplayCancelableProgressBar(
                        ProgressTitle,
                        $"{progressLabel}: {Path.GetFileName(assetPath)} ({i + 1}/{paths.Length})",
                        (float)i / Mathf.Max(1, paths.Length)))
                {
                    throw new OperationCanceledException();
                }
                EnsureSpriteImporter(assetPath);
                // .pxl（PxlImporter）：每节一个 Sprite sub-asset。隐式单节的 sprite.name
                // == 文件 basename → key 与 PNG 规则一致（pathKey）；显式多节 → pathKey/节名。
                if (AssetImporter.GetAtPath(assetPath) is PxlImporter)
                {
                    var relPxl = assetPath.Substring(folderPrefix.Length);
                    var pxlKey = relPxl.Substring(0, relPxl.Length - Path.GetExtension(relPxl).Length);
                    var pxlBase = Path.GetFileNameWithoutExtension(assetPath);
                    var objs = AssetDatabase.LoadAllAssetsAtPath(assetPath);
                    foreach (var s in objs.OfType<Sprite>())
                        result.Add((s.name == pxlBase ? pxlKey : $"{pxlKey}/{s.name}", s));
                    if (tiledOut != null)
                        foreach (var h in objs.OfType<PromptUGUI.Application.PxlSpriteHints>())
                            foreach (var ts in h.TiledSprites)
                                if (ts != null) tiledOut.Add(ts);
                    continue;
                }
#if PROMPTUGUI_HAS_ASEPRITE
                // MF-D4: multi-sprite Aseprite is rejected at validation time; skip it
                // here so a stray first-sprite doesn't sneak into the SpriteSet via
                // LoadAssetAtPath<Sprite>'s arbitrary-first behavior. Note: this
                // LoadAllAssetsAtPath fires for EVERY Aseprite file (single- and
                // multi-sprite) — EnsureSpriteImporter above already paid the same
                // cost. The duplication is accepted per plan §5.5; refactor to a
                // single call if profiling shows it's hot.
                if (AssetImporter.GetAtPath(assetPath) is UnityEditor.U2D.Aseprite.AsepriteImporter)
                {
                    if (AssetDatabase.LoadAllAssetsAtPath(assetPath).OfType<Sprite>().Count() != 1)
                        continue;
                }
#endif
                var sp = AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
                if (sp == null) continue;
                var rel = assetPath.Substring(folderPrefix.Length);
                var ext = Path.GetExtension(rel);
                var pathKey = rel.Substring(0, rel.Length - ext.Length);
                result.Add((pathKey, sp));
            }
            return result;
        }

        // Returns asset paths sorted ordinally for stable downstream output.
        // MF-D1: union t:Texture2D (covers PNG/JPG/.../Aseprite-SpriteSheet + PNG-Default-mode
        // for EnsureSpriteImporter auto-flip) with t:Sprite (covers Aseprite-AnimatedSprite
        // where the main asset is Sprite rather than Texture2D). HashSet by GUID dedupes
        // the overlap (eg. PNG-as-Sprite hits both filters).
        private static string[] EnumerateSpriteSourceGuids(string folderAssetPath)
        {
            var folders = new[] { folderAssetPath };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var g in AssetDatabase.FindAssets("t:Texture2D", folders)) seen.Add(g);
            foreach (var g in AssetDatabase.FindAssets("t:Sprite", folders)) seen.Add(g);
            var paths = new string[seen.Count];
            var idx = 0;
            foreach (var g in seen) paths[idx++] = AssetDatabase.GUIDToAssetPath(g);
            Array.Sort(paths, StringComparer.Ordinal);
            return paths;
        }

        /// <summary>从 EnumerateSpriteSources 结果建一个统一的查找表：pathKey 总是可用；
        /// 当某个裸名（最后一段文件名）在整个表中唯一时，也可以裸名作为别名引用。
        /// 裸名冲突时不写入裸名 → 引用方必须用路径形。</summary>
        internal static Dictionary<string, Sprite> BuildLookup(
            IList<(string pathKey, Sprite sprite)> entries,
            out Dictionary<string, List<string>> bareCandidates)
        {
            var lookup = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            bareCandidates = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (pathKey, sprite) in entries)
            {
                lookup[pathKey] = sprite;
                var slash = pathKey.LastIndexOf('/');
                if (slash < 0) continue; // root file: pathKey IS bare name
                var bare = pathKey.Substring(slash + 1);
                if (!bareCandidates.TryGetValue(bare, out var list))
                {
                    list = new List<string>();
                    bareCandidates[bare] = list;
                }
                list.Add(pathKey);
            }
            // Promote bare → sprite ONLY when unambiguous (single candidate) AND
            // bare doesn't already collide with an existing pathKey (root file with
            // same basename always wins via the earlier lookup[pathKey] = sprite).
            foreach (var kv in bareCandidates)
            {
                var bare = kv.Key;
                var candidates = kv.Value;
                if (candidates.Count != 1) continue;
                if (lookup.ContainsKey(bare)) continue; // root file occupies this key
                lookup[bare] = lookup[candidates[0]];
            }
            return lookup;
        }

        private static void EnsureSpriteImporter(string assetPath)
        {
            var importer = AssetImporter.GetAtPath(assetPath);
            if (importer is TextureImporter ti)
            {
                if (ti.textureType == TextureImporterType.Sprite) return;
                ti.textureType = TextureImporterType.Sprite;
                ti.spriteImportMode = SpriteImportMode.Single;
                ti.textureCompression = TextureImporterCompression.Uncompressed;
                ti.SaveAndReimport();
                return;
            }
#if PROMPTUGUI_HAS_ASEPRITE
            if (importer is UnityEditor.U2D.Aseprite.AsepriteImporter)
            {
                // MF-D4: validate single-sprite contract; do not coerce AsepriteImporter
                // settings — layer/frame configuration is author intent.
                var sprites = AssetDatabase.LoadAllAssetsAtPath(assetPath).OfType<Sprite>().Count();
                if (sprites != 1)
                {
                    Debug.LogError(
                        $"[SpriteSync] Aseprite '{assetPath}' produces {sprites} sprites; " +
                        $"SpriteSet requires exactly 1 sprite per file. Skipping. " +
                        $"Set the AsepriteImporter Import Mode to single-frame output, " +
                        $"or use a different file per icon.");
                }
                return;
            }
#endif
            // Other importer types (eg. SVG via com.unity.vectorgraphics) - silent skip.
        }

        /// <summary>Force every texture under <paramref name="folderAssetPath"/> to the
        /// canonical PromptUGUI format: textureType=Sprite, spriteImportMode=Single,
        /// textureCompression=Uncompressed. Overrides prior author-set TextureImporter
        /// values — explicit "reset" semantics, intended for the SpriteSet inspector
        /// "Reset All Textures Format" button. Returns the number of textures reimported.
        /// Wraps the loop in <see cref="AssetDatabase.StartAssetEditing"/> for batch
        /// throughput.</summary>
        /// <param name="showProgress">When true, drives a cancelable progress bar;
        /// throws <see cref="OperationCanceledException"/> if the user cancels.</param>
        public static int ResetTextureImportSettings(string folderAssetPath,
                                                bool showProgress = false)
        {
            if (string.IsNullOrEmpty(folderAssetPath)) return 0;
            if (!AssetDatabase.IsValidFolder(folderAssetPath))
            {
                Debug.LogError($"[SpriteSync] not a folder: '{folderAssetPath}'");
                return 0;
            }
            // MF-D1b: TextureImporter-only operation; AsepriteImporter resources would be
            // rejected by the importer-type guard anyway, so single t:Texture2D filter
            // is sufficient (and avoids enumerating Aseprite AnimatedSprite which is t:Sprite).
            var guids = AssetDatabase.FindAssets("t:Texture2D", new[] { folderAssetPath });
            var paths = new string[guids.Length];
            for (var i = 0; i < guids.Length; i++) paths[i] = AssetDatabase.GUIDToAssetPath(guids[i]);
            Array.Sort(paths, StringComparer.Ordinal);

            var count = 0;
            try
            {
                AssetDatabase.StartAssetEditing();
                for (var i = 0; i < paths.Length; i++)
                {
                    var assetPath = paths[i];
                    if (showProgress &&
                        EditorUtility.DisplayCancelableProgressBar(
                            ProgressTitle,
                            $"Resetting import format: {Path.GetFileName(assetPath)} " +
                            $"({i + 1}/{paths.Length})",
                            (float)i / Mathf.Max(1, paths.Length)))
                    {
                        throw new OperationCanceledException();
                    }
                    if (AssetImporter.GetAtPath(assetPath) is not TextureImporter imp)
                        continue;
                    imp.textureType = TextureImporterType.Sprite;
                    imp.spriteImportMode = SpriteImportMode.Single;
                    imp.textureCompression = TextureImporterCompression.Uncompressed;
                    imp.SaveAndReimport();
                    count++;
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                if (showProgress) EditorUtility.ClearProgressBar();
            }
            return count;
        }

        /// <summary>Inspector "Apply to All Textures" entry: copy
        /// <paramref name="templateTextureAssetPath"/>'s TextureImporter onto every other
        /// texture under <paramref name="folderAssetPath"/> via
        /// <see cref="EditorUtility.CopySerialized(UnityEngine.Object,UnityEngine.Object)"/>.
        /// The template itself is skipped. Per SpriteSet contract every icon is a single
        /// sprite, so manual slicing data is not expected to leak between textures.
        /// Returns the number of non-template textures that received the settings copy.</summary>
        /// <param name="showProgress">When true, drives a cancelable progress bar;
        /// throws <see cref="OperationCanceledException"/> if the user cancels.</param>
        public static int ApplyImportSettingsToFolder(
            string templateTextureAssetPath,
            string folderAssetPath,
            bool showProgress = false)
        {
            if (string.IsNullOrEmpty(templateTextureAssetPath)) return 0;
            if (string.IsNullOrEmpty(folderAssetPath)) return 0;
            if (!AssetDatabase.IsValidFolder(folderAssetPath))
            {
                Debug.LogError($"[SpriteSync] not a folder: '{folderAssetPath}'");
                return 0;
            }
            if (AssetImporter.GetAtPath(templateTextureAssetPath) is not TextureImporter template)
            {
                Debug.LogError(
                    $"[SpriteSync] template is not a TextureImporter: '{templateTextureAssetPath}'");
                return 0;
            }
            // MF-D1b: TextureImporter-only, same reasoning as ResetTextureImportSettings.
            var guids = AssetDatabase.FindAssets("t:Texture2D", new[] { folderAssetPath });
            var paths = new string[guids.Length];
            for (var i = 0; i < guids.Length; i++) paths[i] = AssetDatabase.GUIDToAssetPath(guids[i]);
            Array.Sort(paths, StringComparer.Ordinal);
            var count = 0;
            try
            {
                AssetDatabase.StartAssetEditing();
                for (var i = 0; i < paths.Length; i++)
                {
                    var assetPath = paths[i];
                    if (string.Equals(assetPath, templateTextureAssetPath, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (showProgress &&
                        EditorUtility.DisplayCancelableProgressBar(
                            ProgressTitle,
                            $"Applying import settings: {Path.GetFileName(assetPath)} " +
                            $"({i + 1}/{paths.Length})",
                            (float)i / Mathf.Max(1, paths.Length)))
                    {
                        throw new OperationCanceledException();
                    }
                    if (AssetImporter.GetAtPath(assetPath) is not TextureImporter dst) continue;
                    EditorUtility.CopySerialized(template, dst);
                    dst.SaveAndReimport();
                    count++;
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                if (showProgress) EditorUtility.ClearProgressBar();
            }
            return count;
        }

        /// <summary>Alphabetically-first <see cref="TextureImporter"/> asset under
        /// <paramref name="folderAssetPath"/> (recursive), as a project-relative
        /// "Assets/..." path. Returns null if the folder is missing or contains no
        /// TextureImporter assets. AsepriteImporter assets are excluded because
        /// AsepriteImporterEditor isn't designed for embedded hosting (NREs in
        /// HasModified when hosted inside SpriteSetEditor). Used by the SpriteSet
        /// inspector to pick a default template for the embedded TextureImporter editor
        /// — sorting keeps the choice stable across filesystem enumeration order
        /// changes.</summary>
        public static string FindFirstTexture(string folderAssetPath)
        {
            if (string.IsNullOrEmpty(folderAssetPath)) return null;
            if (!AssetDatabase.IsValidFolder(folderAssetPath)) return null;
            // MF-D1b: TextureImporter-only template (filterMode source + embedded
            // inspector template). Aseprite SpriteSheet mode produces a t:Texture2D
            // main asset too, so t:Texture2D alone matches Aseprite assets — filter
            // by importer type. Aseprite has no equivalent filterMode and its
            // AsepriteImporterEditor isn't designed to be hosted inside our custom
            // inspector (NREs in HasModified).
            var guids = AssetDatabase.FindAssets("t:Texture2D", new[] { folderAssetPath });
            if (guids.Length == 0) return null;
            var paths = new List<string>(guids.Length);
            for (var i = 0; i < guids.Length; i++)
            {
                var p = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (AssetImporter.GetAtPath(p) is TextureImporter)
                    paths.Add(p);
            }
            if (paths.Count == 0) return null;
            paths.Sort(StringComparer.Ordinal);
            return paths[0];
        }

        private const string V1Extension = ".spriteatlas";
        private const string V2Extension = ".spriteatlasv2";

        /// <summary>
        /// True when this project's Sprite Packer mode (Project Settings › Editor › Sprite Atlas ›
        /// Mode) is one of the Sprite Atlas V2 modes — the format a new atlas is then created in.
        /// </summary>
        public static bool ProjectUsesAtlasV2 => UsesAtlasV2(EditorSettings.spritePackerMode);

        /// <summary>
        /// The two formats are not interchangeable, so the file has to match the mode.
        /// <list type="bullet">
        /// <item>A <c>.spriteatlasv2</c> file is packed by its import ("Sprite Atlas V2 - Enabled"): the
        /// packed pages are import results, there on every machine and after every restart.</item>
        /// <item>A V1 <c>.spriteatlas</c> in such a project is packed only by an explicit pack or by a
        /// build, into a cache that belongs to one machine's Library. Where the cache is missing — a
        /// fresh clone, another worktree, a rebuilt Library — the editor draws every sprite from its
        /// own texture, and nothing fills the cache again: entering Play mode does not pack.</item>
        /// </list>
        /// Unity itself keeps them apart: choosing a V2 mode in Project Settings converts every V1
        /// atlas in the project (see <see cref="UpgradeAtlasesToV2"/> for why that is not relied on),
        /// and it decides which modes those are by this same comparison.
        /// </summary>
        internal static bool UsesAtlasV2(SpritePackerMode mode) => mode >= SpritePackerMode.SpriteAtlasV2;

        /// <summary>True for a V1 <c>.spriteatlas</c> asset.</summary>
        internal static bool IsLegacyAtlas(SpriteAtlas atlas)
        {
            if (atlas == null) return false;
            return AssetDatabase.GetAssetPath(atlas).EndsWith(V1Extension, StringComparison.Ordinal);
        }

        /// <summary>差量同步 atlas 的 packables。返回 true 表示发生了变更。
        /// V2 atlases (`*.spriteatlasv2`) require <see cref="SpriteAtlasAsset.Save"/>
        /// to persist; mutating the runtime <see cref="SpriteAtlas"/> view alone updates
        /// only in-memory state and the editor will show an empty atlas on disk.</summary>
        public static bool UpdateAtlas(SpriteAtlas atlas, Sprite[] desired)
        {
            var path = AssetDatabase.GetAssetPath(atlas);
            if (!string.IsNullOrEmpty(path) &&
                path.EndsWith(V2Extension, StringComparison.Ordinal))
            {
                return UpdateAtlasV2(path, desired);
            }
            return UpdateAtlasV1(atlas, desired);
        }

        private static bool UpdateAtlasV1(SpriteAtlas atlas, Sprite[] desired)
        {
            // Unity 7 marks the V1 atlas API obsolete. It still works there, and a project that
            // keeps V1 atlases needs this path until Unity removes them.
#pragma warning disable CS0618
            var current = atlas.GetPackables();
            if (PackablesEqual(current, desired)) return false;
            atlas.Remove(current);
            var asObjects = new UnityEngine.Object[desired.Length];
            for (var i = 0; i < desired.Length; i++) asObjects[i] = desired[i];
            atlas.Add(asObjects);
#pragma warning restore CS0618
            EditorUtility.SetDirty(atlas);
            SpriteAtlasUtility.PackAtlases(
                new[] { atlas },
                EditorUserBuildSettings.activeBuildTarget);
            return true;
        }

        // V2's packables list lives at m_ImporterData.packables. v2.Add/Remove route
        // through this serialized array but offer no enumeration, and v2.GetMasterAtlas()
        // returns the packed-output runtime view, NOT this input list — which is why a
        // diff against master.GetPackables() lets every sync re-Add and accumulate.
        // Overwrite the array via SerializedObject so re-sync produces a stable result.
        private const string V2PackablesPath = "m_ImporterData.packables";

        private static bool UpdateAtlasV2(string path, Sprite[] desired)
        {
            var v2 = SpriteAtlasAsset.Load(path);
            if (v2 == null)
            {
                Debug.LogError($"[SpriteSync] failed to load V2 atlas at {path}");
                return false;
            }
            var so = new SerializedObject(v2);
            var prop = so.FindProperty(V2PackablesPath);
            if (prop == null || !prop.isArray)
            {
                Debug.LogError(
                    $"[SpriteSync] cannot find '{V2PackablesPath}' on V2 atlas at {path}; " +
                    $"Unity API may have changed");
                return false;
            }

            var current = new UnityEngine.Object[prop.arraySize];
            for (var i = 0; i < prop.arraySize; i++)
                current[i] = prop.GetArrayElementAtIndex(i).objectReferenceValue;
            if (PackablesEqual(current, desired)) return false;

            prop.arraySize = desired.Length;
            for (var i = 0; i < desired.Length; i++)
                prop.GetArrayElementAtIndex(i).objectReferenceValue = desired[i];
            so.ApplyModifiedPropertiesWithoutUndo();

            SpriteAtlasAsset.Save(v2, path);
            AssetDatabase.ImportAsset(path);
            var refreshed = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(path);
            if (refreshed != null)
            {
                SpriteAtlasUtility.PackAtlases(
                    new[] { refreshed },
                    EditorUserBuildSettings.activeBuildTarget);
            }
            return true;
        }

        private static bool PackablesEqual(UnityEngine.Object[] a, Sprite[] b)
        {
            if (a.Length != b.Length) return false;
            var aSet = new HashSet<string>();
            foreach (var o in a)
            {
                var path = AssetDatabase.GetAssetPath(o);
                aSet.Add(AssetDatabase.AssetPathToGUID(path) + "|" + (o as Sprite)?.name);
            }
            foreach (var s in b)
            {
                var path = AssetDatabase.GetAssetPath(s);
                var key = AssetDatabase.AssetPathToGUID(path) + "|" + s.name;
                if (!aSet.Contains(key)) return false;
            }
            return true;
        }

        public static void SyncAll(IEnumerable<PromptUGUI.Application.SpriteSet> sets) =>
            SyncAll(sets, ProjectUsesAtlasV2);

        /// <param name="v2">Whether the project packs Sprite Atlas V2: the format of an atlas that
        /// has to be created, and what an existing V1 atlas is reported against. Tests name it
        /// rather than follow the host project's Sprite Packer mode.</param>
        internal static void SyncAll(IEnumerable<PromptUGUI.Application.SpriteSet> sets, bool v2)
        {
            var setList = new List<PromptUGUI.Application.SpriteSet>(sets);
            // Where each set is saved, taken while all of them are loaded: see Reloaded.
            var setPaths = new string[setList.Count];
            for (var i = 0; i < setList.Count; i++)
                if (setList[i] != null) setPaths[i] = AssetDatabase.GetAssetPath(setList[i]);
            var legacy = new List<string>();
            try
            {
                var refs = ScanXmlReferences(showProgress: true);

                // detect duplicate setNames before any work
                var seen = new HashSet<string>();
                foreach (var s in setList)
                {
                    if (s == null) continue;
                    if (string.IsNullOrEmpty(s.SetName))
                    {
                        Debug.LogError($"[SpriteSync] SpriteSet '{s.name}' has empty setName");
                        return;
                    }
                    if (!seen.Add(s.SetName))
                    {
                        Debug.LogError(
                            $"[SpriteSync] duplicate SpriteSet setName '{s.SetName}'; aborting");
                        return;
                    }
                }

                for (var i = 0; i < setList.Count; i++)
                {
                    var set = Reloaded(setList[i], setPaths[i]);
                    if (set == null) continue;
                    var folder = set.SourceFolderPath;
                    if (string.IsNullOrEmpty(folder) || !AssetDatabase.IsValidFolder(folder))
                    {
                        Debug.LogError($"[SpriteSync] SpriteSet '{set.SetName}': sourceFolder invalid");
                        continue;
                    }
                    var label = $"Set {i + 1}/{setList.Count} '{set.SetName}'";
                    var tiledSprites = new HashSet<Sprite>();
                    var entries = EnumerateSpriteSources(folder, label, tiledSprites);
                    var lookup = BuildLookup(entries, out var bareCandidates);

                    var needed = new HashSet<string>();
                    foreach (var (ns, name) in refs)
                        if (ns == set.SetName) needed.Add(name);
                    foreach (var n in set.AlwaysInclude)
                        if (!string.IsNullOrEmpty(n)) needed.Add(n);

                    var picked = new HashSet<Sprite>();
                    var missing = new List<string>();
                    foreach (var n in needed)
                    {
                        if (lookup.TryGetValue(n, out var sp)) { picked.Add(sp); continue; }
                        // Bare-name reference where multiple subfolders contain a PNG with
                        // that basename — author must disambiguate via path form.
                        if (bareCandidates.TryGetValue(n, out var candidates) &&
                            candidates.Count > 1)
                        {
                            Debug.LogError(
                                $"[SpriteSync] '{set.SetName}': '{n}' is ambiguous; " +
                                $"use the explicit path form. Candidates: " +
                                string.Join(", ", candidates));
                            continue;
                        }
                        missing.Add(n);
                    }
                    if (missing.Count > 0)
                        Debug.LogWarning(
                            $"[SpriteSync] '{set.SetName}': XML references missing sprites: " +
                            string.Join(", ", missing));

                    if (EditorUtility.DisplayCancelableProgressBar(
                            ProgressTitle, $"{label}: packing atlas...",
                            (i + 0.9f) / Mathf.Max(1, setList.Count)))
                    {
                        throw new OperationCanceledException();
                    }

                    // Persist the (key → Sprite) projection SpriteResolverHelpers reads at
                    // runtime: every key in `lookup` (pathKey + unique bare alias) that
                    // resolves to a picked sprite gets one entry on the SpriteSet.
                    var iconSetEntries = new List<(string key, Sprite sprite, bool tiled)>();
                    foreach (var kv in lookup)
                    {
                        if (!picked.Contains(kv.Value)) continue;
                        iconSetEntries.Add((kv.Key, kv.Value, tiledSprites.Contains(kv.Value)));
                    }
                    set.SetEntriesInternal(iconSetEntries);

                    var atlas = EnsureAtlasAsset(set, v2);
                    if (atlas == null) continue;
                    if (IsLegacyAtlas(atlas)) legacy.Add(set.SetName);
                    WarnIfPackingUnsafe(set.SetName, atlas);
                    var pickedArr = new Sprite[picked.Count];
                    var pi = 0;
                    foreach (var sp in picked) pickedArr[pi++] = sp;
                    UpdateAtlas(atlas, pickedArr);
                }

                if (v2 && legacy.Count > 0) WarnLegacyAtlases(legacy);
                AssetDatabase.SaveAssets();
            }
            catch (OperationCanceledException)
            {
                Debug.LogWarning("[SpriteSync] cancelled by user");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        /// <summary>
        /// <paramref name="set"/>, loaded again from <paramref name="assetPath"/> if Unity has
        /// unloaded it meanwhile.
        /// <para>Packing a V1 atlas (<see cref="SpriteAtlasUtility.PackAtlases"/>) ends with Unity
        /// unloading every asset that is neither modified nor referenced from native code — the
        /// sets still waiting their turn in a list among them. A ScriptableObject does not come back
        /// by itself the way a Sprite does: its C# object compares equal to null from then on, and no
        /// longer knows its own path, although the asset is intact. Skipping such a set would leave
        /// every set after the first repacked one unsynced.</para>
        /// </summary>
        private static PromptUGUI.Application.SpriteSet Reloaded(
            PromptUGUI.Application.SpriteSet set, string assetPath)
        {
            if (set != null || string.IsNullOrEmpty(assetPath)) return set;
            return AssetDatabase.LoadAssetAtPath<PromptUGUI.Application.SpriteSet>(assetPath);
        }

        public static IEnumerable<PromptUGUI.Application.SpriteSet> FindAllSpriteSets()
        {
            var guids = AssetDatabase.FindAssets("t:" + nameof(PromptUGUI.Application.SpriteSet));
            foreach (var guid in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var s = AssetDatabase.LoadAssetAtPath<PromptUGUI.Application.SpriteSet>(path);
                if (s != null) yield return s;
            }
        }

        /// <summary>若 SpriteSet.atlas 为 null：先认领 SO 同目录下已有的 &lt;setName&gt; 图集，没有才新建，
        /// 然后回填。新建的格式跟随工程的 Sprite Packer 模式（<see cref="ProjectUsesAtlasV2"/>）：
        /// V2 模式建 &lt;setName&gt;.spriteatlasv2，其余建 &lt;setName&gt;.spriteatlas。
        /// 新建 atlas 的 FilterMode 沿用 sourceFolder 下首个 texture 的 TextureImporter.filterMode，
        /// 这样像素美术 (Point) 与一般贴图 (Bilinear) 在 atlas 上不会被默认值覆盖。</summary>
        internal static SpriteAtlas EnsureAtlasAsset(PromptUGUI.Application.SpriteSet set) =>
            EnsureAtlasAsset(set, ProjectUsesAtlasV2);

        /// <param name="v2">The format of an atlas that has to be created; an atlas that is already
        /// there is used as it is.</param>
        internal static SpriteAtlas EnsureAtlasAsset(PromptUGUI.Application.SpriteSet set, bool v2)
        {
            if (set.Atlas != null) return set.Atlas;
            var setPath = AssetDatabase.GetAssetPath(set);
            if (string.IsNullOrEmpty(setPath))
            {
                Debug.LogError("[SpriteSync] SpriteSet not saved as asset; cannot create atlas");
                return null;
            }
            var dir = Path.GetDirectoryName(setPath).Replace('\\', '/');
            var basePath = $"{dir}/{set.SetName}";

            var atlas = FindAtlasBeside(basePath, v2);
            if (atlas != null)
            {
                Debug.Log(
                    $"[SpriteSync] SpriteSet '{set.SetName}': linked to the atlas already beside it, " +
                    $"'{AssetDatabase.GetAssetPath(atlas)}'");
            }
            else
            {
                atlas = v2
                    ? CreateAtlasV2(basePath + V2Extension, set.SourceFolderPath)
                    : CreateAtlasV1(basePath + V1Extension, set.SourceFolderPath);
                if (atlas == null) return null;
            }
            set.SetAtlasInternal(atlas);
            AssetDatabase.SaveAssets();
            return atlas;
        }

        // A set without an atlas reference may still have its atlas. Unity's own V1 → V2 conversion
        // (choosing a V2 mode in Project Settings) keeps the file name but gives the asset a new
        // GUID, so every reference to it reads null afterwards. Creating another atlas then would
        // pack each sprite twice; take back the one that is there.
        private static SpriteAtlas FindAtlasBeside(string basePath, bool preferV2)
        {
            var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(
                basePath + (preferV2 ? V2Extension : V1Extension));
            if (atlas != null) return atlas;
            return AssetDatabase.LoadAssetAtPath<SpriteAtlas>(
                basePath + (preferV2 ? V1Extension : V2Extension));
        }

        private static SpriteAtlas CreateAtlasV1(string atlasPath, string sourceFolder)
        {
            var atlas = new SpriteAtlas();
            AssetDatabase.CreateAsset(atlas, atlasPath);
            atlas.SetPackingSettings(SafePacking(atlas.GetPackingSettings()));
            var filter = TemplateFilterMode(sourceFolder);
            if (filter.HasValue)
            {
                var ts = atlas.GetTextureSettings();
                ts.filterMode = filter.Value;
                atlas.SetTextureSettings(ts);
            }
            return atlas;
        }

        // In V2 the file holds only the packing input (a SpriteAtlasAsset) and the settings live on
        // its importer; the SpriteAtlas the rest of this tool handles is what the import produces.
        private static SpriteAtlas CreateAtlasV2(string atlasPath, string sourceFolder)
        {
            var importer = WriteV2Asset(atlasPath, new SpriteAtlasAsset());
            if (importer == null) return null;
            importer.packingSettings = SafePacking(importer.packingSettings);
            var filter = TemplateFilterMode(sourceFolder);
            if (filter.HasValue)
            {
                var ts = importer.textureSettings;
                ts.filterMode = filter.Value;
                importer.textureSettings = ts;
            }
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<SpriteAtlas>(atlasPath);
        }

        /// <summary>Writes <paramref name="asset"/> as the V2 atlas file at
        /// <paramref name="atlasPath"/>, imports it and returns its importer — null, with an error
        /// logged, if Unity did not take the file as one. The instance is used up.</summary>
        private static SpriteAtlasImporter WriteV2Asset(string atlasPath, SpriteAtlasAsset asset)
        {
            try
            {
                SpriteAtlasAsset.Save(asset, atlasPath);
            }
            finally
            {
                // Save writes the file; the instance was only the carrier.
                if (!EditorUtility.IsPersistent(asset)) UnityEngine.Object.DestroyImmediate(asset);
            }
            AssetDatabase.ImportAsset(atlasPath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(atlasPath) is SpriteAtlasImporter importer &&
                AssetDatabase.LoadAssetAtPath<SpriteAtlas>(atlasPath) != null)
            {
                return importer;
            }
            Debug.LogError($"[SpriteSync] '{atlasPath}' was not imported as a Sprite Atlas V2 asset");
            return null;
        }

        /// <summary>
        /// Reports the sets whose atlas is a V1 file while the project packs V2 (see
        /// <see cref="UsesAtlasV2"/> for what goes wrong). Reported, not converted: a sync also runs
        /// unattended — on save, before a build — and the conversion cannot be undone from Unity.
        /// </summary>
        private static void WarnLegacyAtlases(List<string> names)
        {
            Debug.LogWarning(
                $"[SpriteSync] {names.Count} SpriteSet atlas(es) are Sprite Atlas V1 files " +
                $"(.spriteatlas), but this project's Sprite Packer mode is Sprite Atlas V2: " +
                $"{string.Join(", ", names)}. The editor does not pack those by itself: it draws " +
                "from one only while this machine's Library holds a packed cache of it. After a " +
                "fresh clone or a rebuilt Library each sprite draws from its own texture — no " +
                "batching, sprites that have to share a texture do not, and the editor no longer " +
                "shows what a build does. Run Tools › PromptUGUI › Sprite › Upgrade Atlases to V2.");
        }

        /// <summary>
        /// Converts the V1 atlas of each given set to V2, in place: the file becomes
        /// <c>&lt;name&gt;.spriteatlasv2</c> with the same GUID, its packing list, its texture and
        /// packing settings and its per-platform overrides are carried over, and the set is pointed
        /// at the result.
        /// Sets that are already on V2, or have no atlas, are skipped.
        /// <para>For a project whose Sprite Packer mode is a V2 one (<see cref="ProjectUsesAtlasV2"/>);
        /// under any other mode a V2 atlas stays unpacked in the editor. Unity cannot convert a V2
        /// atlas back — version control can.</para>
        /// <para>Unity has a conversion of its own, run when a V2 mode is chosen in Project Settings.
        /// It gives every atlas a new GUID, which empties each <c>SpriteSet.atlas</c> and drops the
        /// atlas from whatever addressed it by GUID (Addressables entries and labels); this one keeps
        /// the GUID. The object inside the file is a different one in V2 all the same, so any other
        /// asset that references the atlas directly has to be pointed at it again.</para>
        /// </summary>
        /// <returns>The number of atlases converted.</returns>
        public static int UpgradeAtlasesToV2(IEnumerable<PromptUGUI.Application.SpriteSet> sets)
        {
            // One atlas may serve several sets: convert it once, re-point all of them. Each set is
            // kept with its path, to find it again should Unity unload it meanwhile (see Reloaded).
            var atlasPaths = new List<string>();
            var owners = new Dictionary<string, List<(PromptUGUI.Application.SpriteSet set, string path)>>(
                StringComparer.Ordinal);
            foreach (var set in sets)
            {
                if (set == null || !IsLegacyAtlas(set.Atlas)) continue;
                var atlasPath = AssetDatabase.GetAssetPath(set.Atlas);
                if (!owners.TryGetValue(atlasPath, out var list))
                {
                    list = new List<(PromptUGUI.Application.SpriteSet, string)>();
                    owners[atlasPath] = list;
                    atlasPaths.Add(atlasPath);
                }
                list.Add((set, AssetDatabase.GetAssetPath(set)));
            }

            var converted = 0;
            try
            {
                foreach (var atlasPath in atlasPaths)
                {
                    var atlas = UpgradeAtlasToV2(atlasPath);
                    if (atlas == null) continue;
                    foreach (var (set, setPath) in owners[atlasPath])
                    {
                        var owner = Reloaded(set, setPath);
                        if (owner != null) owner.SetAtlasInternal(atlas);
                    }
                    converted++;
                }
            }
            finally
            {
                // Also when a later atlas throws: the ones converted so far keep their sets.
                if (converted > 0) AssetDatabase.SaveAssets();
            }
            return converted;
        }

        private static SpriteAtlas UpgradeAtlasToV2(string legacyPath)
        {
            var legacy = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(legacyPath);
            if (legacy == null) return null;
            if (legacy.isVariant)
            {
                Debug.LogWarning(
                    $"[SpriteSync] '{legacyPath}' is a variant atlas and was left as it is: its " +
                    "master has to be converted first, and the link between the two set again by hand.");
                return null;
            }
            var v2Path = legacyPath.Substring(0, legacyPath.Length - V1Extension.Length) + V2Extension;
            if (AssetDatabase.GetMainAssetTypeAtPath(v2Path) != null || File.Exists(v2Path))
            {
                Debug.LogError(
                    $"[SpriteSync] cannot upgrade '{legacyPath}': '{v2Path}' already exists. " +
                    "Remove or rename one of the two.");
                return null;
            }

            // Read everything first: the V1 object is gone once the file has been renamed.
            // A packable whose asset no longer exists is left behind.
            // Reading a V1 atlas is what converting it takes, obsolete in Unity 7 or not.
#pragma warning disable CS0618
            var packables = legacy.GetPackables().Where(o => o != null).ToArray();
#pragma warning restore CS0618
            var packing = legacy.GetPackingSettings();
            var texture = legacy.GetTextureSettings();
            var includeInBuild = legacy.IsIncludeInBuild();
            var platforms = ReadPlatformSettings(legacy, legacyPath);
            var secondary = new SerializedObject(legacy)
                .FindProperty("m_EditorData.secondaryTextureSettings");
            var hasSecondary = secondary != null && secondary.isArray && secondary.arraySize > 0;
            var asset = new SpriteAtlasAsset();
            if (packables.Length > 0) asset.Add(packables);

            // The rename keeps the GUID (and goes through version control); the content, a V1
            // object until now, is then written anew.
            var error = AssetDatabase.MoveAsset(legacyPath, v2Path);
            if (!string.IsNullOrEmpty(error))
            {
                UnityEngine.Object.DestroyImmediate(asset);
                Debug.LogError($"[SpriteSync] cannot upgrade '{legacyPath}': {error}");
                return null;
            }
            var importer = WriteV2Asset(v2Path, asset);
            if (importer == null) return null;
            importer.packingSettings = packing;
            importer.textureSettings = texture;
            importer.includeInBuild = includeInBuild;
            foreach (var platform in platforms) importer.SetPlatformSettings(platform);
            importer.SaveAndReimport();

            if (hasSecondary)
                Debug.LogWarning(
                    $"[SpriteSync] '{v2Path}': the secondary texture settings of the V1 atlas were " +
                    "not carried over; enter them again in the atlas inspector.");
            Debug.Log($"[SpriteSync] upgraded '{legacyPath}' to '{v2Path}'");
            return AssetDatabase.LoadAssetAtPath<SpriteAtlas>(v2Path);
        }

        // Per-platform settings are read by name, and the names come from the atlas's own serialized
        // list: a platform this code has never heard of is carried too, and so is the inspector's
        // Default tab (max size, format, compression), which is one more entry of that list. An
        // entry whose override is off has no effect, and the V2 importer does not keep it (seen on
        // Unity 6): only the values that tab would start from, were it ticked, are lost.
        private static List<TextureImporterPlatformSettings> ReadPlatformSettings(
            SpriteAtlas legacy, string legacyPath)
        {
            var result = new List<TextureImporterPlatformSettings>();
            var list = new SerializedObject(legacy).FindProperty("m_EditorData.platformSettings");
            if (list == null || !list.isArray) return result;
            for (var i = 0; i < list.arraySize; i++)
            {
                var name = list.GetArrayElementAtIndex(i).FindPropertyRelative("m_BuildTarget");
                if (name == null || string.IsNullOrEmpty(name.stringValue)) continue;
                result.Add(legacy.GetPlatformSettings(name.stringValue));
            }
            if (result.Count < list.arraySize)
                Debug.LogWarning(
                    $"[SpriteSync] '{legacyPath}': {list.arraySize - result.Count} per-platform " +
                    "setting(s) could not be read and were not carried over; check the atlas " +
                    "inspector after the upgrade.");
            return result;
        }

        /// <summary>
        /// Packing rules a sprite that may be blurred or made to glow depends on (spec 2026-09-02
        /// §4.5). Both effects clamp every sample to the sprite's own uv rectangle, which is only
        /// true of THIS sprite while:
        /// <list type="bullet">
        /// <item><c>enableRotation</c> is off — a rotated entry's uv axes run across the sprite's own
        /// (uGUI's <c>Image</c> already draws those wrong, quite apart from the fx), so the radius
        /// would be measured along the wrong axis.</item>
        /// <item><c>enableTightPacking</c> is off — tight packing lets a neighbour's pixels sit inside
        /// this sprite's transparent corners. Invisible while nothing reads them; a blurred alpha
        /// reads them, and they surface as a smear of the wrong picture.</item>
        /// </list>
        /// Applied to atlases this tool creates. An existing one is only reported
        /// (<see cref="WarnIfPackingUnsafe"/>): changing it needs a Pack Preview and reshuffles every
        /// sprite, which is the author's call, not a side effect of a sync.
        /// </summary>
        private static SpriteAtlasPackingSettings SafePacking(SpriteAtlasPackingSettings ps)
        {
            ps.enableRotation = false;
            ps.enableTightPacking = false;
            return ps;
        }

        /// <summary>Reports an atlas whose packing would break blur / glow on its sprites; see
        /// <see cref="SafePacking"/> for why it does not just fix it.</summary>
        internal static void WarnIfPackingUnsafe(string setName, SpriteAtlas atlas)
        {
            if (atlas == null) return;
            var ps = atlas.GetPackingSettings();
            if (!ps.enableRotation && !ps.enableTightPacking) return;

            var offenders = ps.enableRotation && ps.enableTightPacking
                ? "enableRotation and enableTightPacking are"
                : ps.enableRotation ? "enableRotation is" : "enableTightPacking is";

            Debug.LogWarning(
                $"[SpriteSync] '{setName}': {offenders} on in this atlas. blur= / glow= on its " +
                "sprites sample the atlas around each sprite and rely on the sprite's rectangle " +
                "holding only that sprite — rotation turns the uv axes, tight packing lets " +
                "neighbours into the transparent corners. Turn both off in the SpriteAtlas " +
                "inspector, then Pack Preview. (Nothing is changed automatically: repacking moves " +
                "every sprite.)");
        }

        /// <summary>The filter mode a new atlas takes from its source folder; null when the folder
        /// gives no hint, which leaves the atlas at Unity's default.</summary>
        private static FilterMode? TemplateFilterMode(string folderAssetPath)
        {
            var firstTexture = FindFirstTexture(folderAssetPath);
            if (firstTexture == null)
            {
                // 纯 .pxl 文件夹：PxlImporter 贴图恒为 point-filter 像素画 → atlas 跟随。
                if (HasPxlSource(folderAssetPath)) return FilterMode.Point;
                return null;
            }
            if (AssetImporter.GetAtPath(firstTexture) is TextureImporter ti) return ti.filterMode;
            return null;
        }

        private static bool HasPxlSource(string folderAssetPath)
        {
            if (string.IsNullOrEmpty(folderAssetPath)) return false;
            if (!AssetDatabase.IsValidFolder(folderAssetPath)) return false;
            foreach (var g in AssetDatabase.FindAssets("t:Texture2D", new[] { folderAssetPath }))
            {
                if (AssetImporter.GetAtPath(AssetDatabase.GUIDToAssetPath(g)) is PxlImporter)
                    return true;
            }
            return false;
        }
    }
}
