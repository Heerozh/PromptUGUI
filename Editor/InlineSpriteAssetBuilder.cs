using System.Collections.Generic;
using System.IO;
using PromptUGUI.Application;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.TextCore;

namespace PromptUGUI.Editor
{
    /// <summary>
    /// Editor-only: bakes the sprites of every SpriteSet flagged <c>generateTmpSpriteAsset</c> —
    /// every bare name of the set, or only the ones its <c>inlineNames</c> lists — into a single
    /// global <see cref="TMPro.TMP_SpriteAsset"/> so authors can use native TMP
    /// <c>&lt;sprite name="..."&gt;</c> inline markup.
    /// <para>Names are matched and kept unique the way TMP looks them up
    /// (<see cref="TMP_TextUtilities.GetHashCode(string)"/>, which folds ASCII case): a name TMP
    /// would resolve to two sprites is an error, never a silent pick.</para>
    /// <para>The table owns a copy of the pixels and nothing else: no reference back to the
    /// source sprites (those would load, and ship, with TMP Settings) and a non-readable sheet
    /// (a readable one keeps a second, CPU-side copy in a player).</para>
    /// <para>Each glyph is the sprite's own rectangle, copied from the texture it was imported
    /// from — never from a packed atlas page — so from uncompressed sources the bake comes out
    /// byte for byte the same on every machine, whatever state the atlases are in.</para>
    /// The pure <see cref="SelectInlineCandidates"/> / <see cref="BuildInlineGlyphTable"/> are
    /// unit-tested; the asset I/O lives in <see cref="CollectSources"/>, <see cref="Generate"/>
    /// and <see cref="RegenerateFromProject"/>.
    /// Spec: docs~/superpowers/specs/2026-12-13-inline-sprite-names-design.md.
    /// </summary>
    public static class InlineSpriteAssetBuilder
    {
        public struct Glyph
        {
            public string name;
            public Sprite sprite;
        }

        /// <summary>One flagged set as the builder sees it, read from its source folder by
        /// <see cref="CollectSources"/>.</summary>
        internal sealed class InlineSetSource
        {
            public string Set;

            /// <summary>The set's bare keys — the names <c>&lt;sprite name&gt;</c> can use — in
            /// <see cref="SpriteAtlasSyncer.BuildLookup"/> order, each with the file key it stands
            /// for (the name itself for a file at the folder root) and its sprite.</summary>
            public List<(string name, string path, Sprite sprite)> Bare =
                new List<(string, string, Sprite)>();

            /// <summary>Bare names BuildLookup refused to promote: files in two or more
            /// subfolders share the name and no root file holds it. Name → the competing path
            /// keys.</summary>
            public Dictionary<string, List<string>> Ambiguous =
                new Dictionary<string, List<string>>(System.StringComparer.Ordinal);

            /// <summary>The set's <c>inlineNames</c> as authored, blank rows included.</summary>
            public IReadOnlyList<string> InlineNames = System.Array.Empty<string>();
        }

        /// <summary>The key TMP looks a sprite name up by. Names with equal keys are one name to
        /// <c>&lt;sprite name&gt;</c>: TMP upper-cases ASCII (and maps <c>" ' \</c> and control
        /// characters to <c>-</c>) while hashing, and keys its name table by the hash alone —
        /// <c>TMP_SpriteAsset.UpdateLookupTables</c> keeps the first of two equal keys.</summary>
        private static int TmpNameKey(string name) => TMP_TextUtilities.GetHashCode(name);

        /// <summary>Everything in one set that answers to one TMP name.</summary>
        private sealed class NameGroup
        {
            public readonly List<string> Spellings = new List<string>();
            public readonly List<string> Files = new List<string>();
            public int BareCount;
            public bool Shared;   // a name BuildLookup refused to promote is part of it

            /// <summary>Exactly one sprite answers to the name: it can be baked.</summary>
            public bool Clean => BareCount == 1 && !Shared;

            public string Label() => string.Join(" / ", Spellings) + " (" + string.Join(", ", Files) + ")";
        }

        private const int MaxListedInWarning = 20;

        /// <summary>
        /// Picks, set by set, the bare names to bake. Pure: no asset access.
        /// <list type="bullet">
        /// <item>A set whose <c>inlineNames</c> holds no non-blank entry gives every bare name it
        /// has; otherwise only the listed ones, matched the way TMP matches names. The result
        /// keeps <see cref="InlineSetSource.Bare"/> order and the set's own spelling; the order,
        /// case and repeats of the list do not matter.</item>
        /// <item>Names TMP cannot tell apart inside one set — case variants, or a name files in
        /// two subfolders share — are never baked: listed, they are an error; left out while the
        /// whole set is baked, they get a warning.</item>
        /// <item>A listed name the set lacks, one written as a path or with a <c>set:</c> prefix,
        /// and two sets sharing a <c>setName</c> are errors.</item>
        /// </list>
        /// The caller aborts on any error. Clashes between sets are <see cref="BuildInlineGlyphTable"/>'s
        /// job, so they are judged on what is actually baked.
        /// </summary>
        internal static List<(string set, string name, Sprite sprite)> SelectInlineCandidates(
            IReadOnlyList<InlineSetSource> sources, List<string> errors, List<string> warnings)
        {
            var picked = new List<(string, string, Sprite)>();
            var setNames = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var src in sources)
            {
                if (src == null || string.IsNullOrEmpty(src.Set)) continue;
                if (!setNames.Add(src.Set))
                {
                    errors.Add($"more than one flagged SpriteSet has setName '{src.Set}' — give each set its own.");
                    continue;
                }

                var groups = new Dictionary<int, NameGroup>();
                foreach (var (name, path, _) in src.Bare)
                {
                    var g = GroupOf(groups, name);
                    g.BareCount++;
                    g.Files.Add(path);
                }
                foreach (var kv in src.Ambiguous)
                {
                    var g = GroupOf(groups, kv.Key);
                    g.Shared = true;
                    g.Files.AddRange(kv.Value);
                }

                var listed = ListedKeys(src, groups, errors);
                if (listed == null) WarnAmbiguous(src.Set, groups, warnings);

                foreach (var (name, _, sprite) in src.Bare)
                {
                    var key = TmpNameKey(name);
                    if (!groups[key].Clean) continue;
                    if (listed != null && !listed.Contains(key)) continue;
                    picked.Add((src.Set, name, sprite));
                }
            }
            return picked;
        }

        private static NameGroup GroupOf(Dictionary<int, NameGroup> groups, string name)
        {
            var key = TmpNameKey(name);
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = new NameGroup();
            if (!g.Spellings.Contains(name)) g.Spellings.Add(name);
            return g;
        }

        /// <summary>The TMP keys a set's <c>inlineNames</c> asks for, or <c>null</c> when it holds
        /// no non-blank entry — the whole set then. Bad entries go to <paramref name="errors"/>.</summary>
        private static HashSet<int> ListedKeys(
            InlineSetSource src, Dictionary<int, NameGroup> groups, List<string> errors)
        {
            HashSet<int> listed = null;
            var seen = new HashSet<int>();
            foreach (var raw in src.InlineNames ?? System.Array.Empty<string>())
            {
                var entry = raw?.Trim();
                if (string.IsNullOrEmpty(entry)) continue;
                listed ??= new HashSet<int>();
                var key = TmpNameKey(entry);
                if (!seen.Add(key)) continue;   // a repeat, whatever its case

                var colon = entry.IndexOf(':');
                if (colon >= 0)
                {
                    errors.Add($"SpriteSet '{src.Set}': inline name '{entry}' carries a set prefix — " +
                               $"list the bare name '{entry.Substring(colon + 1)}'.");
                    continue;
                }
                var slash = entry.LastIndexOf('/');
                if (slash >= 0)
                {
                    errors.Add($"SpriteSet '{src.Set}': inline name '{entry}' is a path — inline sprites " +
                               $"go by bare name ('{entry.Substring(slash + 1)}'), which works only while " +
                               "a single file in the set has it.");
                    continue;
                }
                if (!groups.TryGetValue(key, out var g))
                {
                    errors.Add($"SpriteSet '{src.Set}': inline name '{entry}' matches no sprite in the set " +
                               "(write the file name, or the .pxl section name, without extension).");
                    continue;
                }
                if (!g.Clean)
                {
                    errors.Add($"SpriteSet '{src.Set}': inline name '{entry}' is ambiguous — more than one " +
                               $"sprite in the set answers to it: {g.Label()}. TMP matches <sprite name> " +
                               "ignoring case; rename the files so only one does.");
                    continue;
                }
                listed.Add(key);
            }
            return listed;
        }

        private static void WarnAmbiguous(string set, Dictionary<int, NameGroup> groups, List<string> warnings)
        {
            var dropped = new List<string>();
            var count = 0;
            foreach (var g in groups.Values)
            {
                if (g.Clean) continue;
                if (count++ < MaxListedInWarning) dropped.Add(g.Label());
            }
            if (count == 0) return;
            if (count > MaxListedInWarning) dropped.Add($"… and {count - MaxListedInWarning} more");
            warnings.Add($"SpriteSet '{set}': {count} name(s) stay out of the inline sprite asset, each " +
                         "answered to by more than one sprite in the set (TMP matches <sprite name> " +
                         $"ignoring case): {string.Join("; ", dropped)}. Rename the files to bake them.");
        }

        /// <summary>Merge flat (set, name, sprite) candidates into a glyph list unique by the name
        /// TMP looks up — names differing only in ASCII case are one name. Two candidates that
        /// TMP cannot tell apart are a hard collision: the first one's name is added to
        /// <paramref name="collisions"/>, the error names both sides, and the merge returns an
        /// EMPTY list (caller aborts, matching the atlas syncer's no-silent-overwrite contract).
        /// The very same entry listed twice is not a collision.</summary>
        public static List<Glyph> BuildInlineGlyphTable(
            IReadOnlyList<(string set, string name, Sprite sprite)> candidates,
            out List<string> collisions)
        {
            collisions = new List<string>();
            var owner = new Dictionary<int, (string set, string name, Sprite sprite)>();
            var ordered = new List<Glyph>();
            var clashes = new List<string>();

            foreach (var (set, name, sprite) in candidates)
            {
                if (string.IsNullOrEmpty(name) || sprite == null) continue;
                var key = TmpNameKey(name);
                if (owner.TryGetValue(key, out var first))
                {
                    if (first.set == set && first.name == name && first.sprite == sprite) continue;
                    if (!collisions.Contains(first.name)) collisions.Add(first.name);
                    clashes.Add($"'{first.name}' (set '{first.set}') / '{name}' (set '{set}')");
                    continue;
                }
                owner[key] = (set, name, sprite);
                ordered.Add(new Glyph { name = name, sprite = sprite });
            }

            if (collisions.Count > 0)
            {
                Debug.LogError(
                    "[InlineSprite] glyph name collision: " + string.Join(", ", clashes) +
                    ". TMP matches <sprite name> ignoring case, so each pair is one name to it. " +
                    "Rename one side, or leave it out of its set's inlineNames. " +
                    "The inline sprite asset is not rebuilt.");
                return new List<Glyph>();
            }
            return ordered;
        }

        /// <summary>Read each set's bare names, and the names its subfolders share, from its source
        /// folder through the atlas syncer's own <see cref="SpriteAtlasSyncer.BuildLookup"/>: a name
        /// is inline-addressable exactly when <c>&lt;Icon name="set:name"&gt;</c> could use it
        /// bare. Path-only keys (containing '/') are not.</summary>
        internal static List<InlineSetSource> CollectSources(IReadOnlyList<SpriteSet> sets)
        {
            var result = new List<InlineSetSource>();
            foreach (var set in sets)
            {
                if (set == null || string.IsNullOrEmpty(set.SetName)) continue;
                var entries = SpriteAtlasSyncer.EnumerateSpriteSources(set.SourceFolderPath);
                var lookup = SpriteAtlasSyncer.BuildLookup(entries, out var bareCandidates);
                var src = new InlineSetSource { Set = set.SetName, InlineNames = set.InlineNames };
                foreach (var kv in lookup)
                {
                    if (kv.Key.IndexOf('/') >= 0) continue;    // path-only → not inline-addressable
                    // A promoted alias stands for its single subfolder file, a root file for itself.
                    var path = bareCandidates.TryGetValue(kv.Key, out var files) && files.Count == 1 &&
                               lookup[files[0]] == kv.Value
                        ? files[0]
                        : kv.Key;
                    src.Bare.Add((kv.Key, path, kv.Value));
                }
                foreach (var kv in bareCandidates)
                    if (kv.Value.Count > 1 && !lookup.ContainsKey(kv.Key))   // no root file holds it
                        src.Ambiguous[kv.Key] = kv.Value;
                result.Add(src);
            }
            return result;
        }

        /// <summary>The (set, bareName, sprite) candidates the given sets would bake (see
        /// <see cref="SelectInlineCandidates"/>). Problems are logged; after an error the result is
        /// empty, as <see cref="Generate(IReadOnlyList{SpriteSet}, string)"/> would bake nothing.</summary>
        public static List<(string set, string name, Sprite sprite)> CollectCandidates(
            IReadOnlyList<SpriteSet> flaggedSets)
        {
            var candidates = SelectAndReport(flaggedSets, null, out var failed);
            return failed ? new List<(string, string, Sprite)>() : candidates;
        }

        private static List<(string set, string name, Sprite sprite)> SelectAndReport(
            IReadOnlyList<SpriteSet> sets, string outputPath, out bool failed)
        {
            var errors = new List<string>();
            var warnings = new List<string>();
            var candidates = SelectInlineCandidates(CollectSources(sets), errors, warnings);
            foreach (var w in warnings) Debug.LogWarning("[InlineSprite] " + w);
            failed = errors.Count > 0;
            if (failed)
            {
                var kept = string.IsNullOrEmpty(outputPath) ? "" : $" — '{outputPath}' keeps its previous contents";
                Debug.LogError($"[InlineSprite] inline sprite asset not rebuilt{kept}. Fix:\n  • " +
                               string.Join("\n  • ", errors));
            }
            return candidates;
        }

        /// <summary>Fixed output location for the single global inline sprite asset, in the
        /// host project (not the package). Mirrors where generated atlases live — next to
        /// nothing in particular, so a stable dedicated folder is used.</summary>
        public const string OutputPath = "Assets/PromptUGUI.Generated/InlineSprites.asset";

        /// <summary>Rebuild the global inline sprite asset from every flagged SpriteSet in the
        /// project. No flagged sets → no asset created, TMP settings left untouched (an earlier
        /// bake still on disk earns a warning).</summary>
        public static TMP_SpriteAsset RegenerateFromProject() => RegenerateFromProject(out _);

        /// <param name="failed">See <see cref="Generate(IReadOnlyList{SpriteSet}, string, out bool)"/>.</param>
        internal static TMP_SpriteAsset RegenerateFromProject(out bool failed)
        {
            failed = false;
            var flagged = new List<(string path, SpriteSet set)>();
            foreach (var s in SpriteAtlasSyncer.FindAllSpriteSets())
                if (s != null && s.GenerateTmpSpriteAsset) flagged.Add((AssetDatabase.GetAssetPath(s), s));
            if (flagged.Count == 0)
            {
                WarnIfLeftStale(OutputPath, "no SpriteSet has generateTmpSpriteAsset on");
                return null;
            }
            // FindAssets promises no order, and the glyph order — so the file — must not follow it.
            flagged.Sort((a, b) => string.CompareOrdinal(a.path, b.path));
            return Generate(flagged.ConvertAll(f => f.set), OutputPath, out failed);
        }

        /// <summary>Collect → select (abort on a bad inline name) → merge (abort on a collision) →
        /// pack a dedicated point-filtered RGBA32 sheet → build glyph/character tables → write
        /// the <c>.asset</c> (texture + material as sub-assets, overwritten IN PLACE when the
        /// file already exists) → wire as the global <see cref="TMP_Settings"/> default sprite
        /// asset. Returns the asset, or <c>null</c> when nothing was written: no glyphs, no
        /// graphics device, or an error (already logged).</summary>
        public static TMP_SpriteAsset Generate(
            IReadOnlyList<SpriteSet> flaggedSets, string outputPath) =>
            Generate(flaggedSets, outputPath, out _);

        /// <param name="failed">True when the sets themselves are in error — a bad inline name, a
        /// name TMP would find twice, two sets sharing a setName — and nothing was written.
        /// Having nothing to bake, or no graphics device to bake with, is not a failure.</param>
        internal static TMP_SpriteAsset Generate(
            IReadOnlyList<SpriteSet> flaggedSets, string outputPath, out bool failed)
        {
            var candidates = SelectAndReport(flaggedSets, outputPath, out failed);
            if (failed) return null;
            var glyphs = BuildInlineGlyphTable(candidates, out var collisions);
            if (collisions.Count > 0)   // already logged; do not half-write
            {
                failed = true;
                return null;
            }
            if (glyphs.Count == 0)
            {
                WarnIfLeftStale(outputPath, "the flagged SpriteSets hold no sprite to bake");
                return null;
            }
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                // The sources are read back from the GPU: without a device that would read
                // nothing and overwrite the sheet with blank pixels.
                Debug.LogWarning(
                    $"[InlineSprite] no graphics device (batch mode with -nographics?): '{outputPath}' " +
                    "is left as it is — baking reads the sprites through the GPU.");
                return null;
            }

            // 1) Copy each sprite's own pixels (never a packed atlas page) and pack them into
            //    one point-filtered RGBA32 sheet.
            var copies = new Texture2D[glyphs.Count];
            var lossy = new List<string>();
            for (var i = 0; i < glyphs.Count; i++)
            {
                copies[i] = ReadSpritePixels(glyphs[i].sprite, out var compressedAs);
                if (compressedAs != null) lossy.Add($"'{glyphs[i].name}' ({compressedAs})");
            }
            if (lossy.Count > 0)
                Debug.LogWarning(
                    "[InlineSprite] inline sprites read from compressed textures: " + string.Join(", ", lossy) +
                    ". The sheet keeps their compression artifacts and can come out differently on another " +
                    "machine or build target; set Compression to None on those textures for an exact bake " +
                    "that is the same everywhere.");
            var sheet = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            var uv = sheet.PackTextures(copies, 2, 4096, false);
            sheet.Apply(false, false);
            sheet.name = Path.GetFileNameWithoutExtension(outputPath) + " Atlas";
            foreach (var c in copies) Object.DestroyImmediate(c);

            var texW = sheet.width;
            var texH = sheet.height;

            // 2) Build glyph + character tables (GlyphRect origin is bottom-left, matching UV).
            //    The glyphs do NOT keep TMP_SpriteGlyph.sprite: TMP never reads it at runtime,
            //    and it would hang the source sprite — and the texture or atlas page it is drawn
            //    from — on TMP Settings, which loads from Resources and stays in memory.
            var glyphTable = new List<TMP_SpriteGlyph>(glyphs.Count);
            var charTable = new List<TMP_SpriteCharacter>(glyphs.Count);
            for (var i = 0; i < glyphs.Count; i++)
            {
                var r = uv[i];
                int x = Mathf.RoundToInt(r.x * texW), y = Mathf.RoundToInt(r.y * texH);
                int w = Mathf.RoundToInt(r.width * texW), h = Mathf.RoundToInt(r.height * texH);
                var glyph = new TMP_SpriteGlyph(
                    (uint)i,
                    new GlyphMetrics(w, h, 0f, h, w),     // bearingX 0, bearingY h (baseline-sit), advance w
                    new GlyphRect(x, y, w, h),
                    1.0f, 0);
                glyphTable.Add(glyph);

                charTable.Add(new TMP_SpriteCharacter(0xFFFE, glyph)
                {
                    name = glyphs[i].name,
                    glyphIndex = (uint)i,
                });
            }

            // 3) Write the asset (+ texture/material sub-assets). Overwrite the EXISTING
            //    objects whenever the file already has this builder's shape: Unity hands out a
            //    fresh local file ID to everything passed to AddObjectToAsset, so recreating
            //    the sub-assets re-anchors `spriteSheet:` / `m_Material:` on every rebuild and
            //    churns the file in git even when not a single pixel changed.
            var spriteAsset = LoadReusable(outputPath, out var sheetAsset, out var mat);
            var reusing = spriteAsset != null;
            if (reusing)
            {
                // Move the freshly packed pixels into the existing texture object and drop the
                // temporary one — the asset keeps its identity, only its contents change. The
                // saved sheet is non-readable, and Reinitialize / SetPixels32 need it readable.
                SetReadable(sheetAsset, true);
                sheetAsset.Reinitialize(texW, texH, TextureFormat.RGBA32, false);
                sheetAsset.filterMode = FilterMode.Point;
                sheetAsset.SetPixels32(sheet.GetPixels32());
                sheetAsset.Apply(false, false);
                Object.DestroyImmediate(sheet);
                sheet = sheetAsset;
            }
            else
            {
                // No asset, or one whose shape we cannot safely reuse (wrong type, stale extra
                // sub-assets) — delete it so nothing accumulates, then build from scratch.
                if (AssetDatabase.LoadMainAssetAtPath(outputPath) != null)
                    AssetDatabase.DeleteAsset(outputPath);
                EnsureFolder(Path.GetDirectoryName(outputPath).Replace('\\', '/'));
                spriteAsset = ScriptableObject.CreateInstance<TMP_SpriteAsset>();
                mat = new Material(Shader.Find("TextMeshPro/Sprite"));
            }

            spriteAsset.name = Path.GetFileNameWithoutExtension(outputPath);
            sheet.name = spriteAsset.name + " Atlas";
            mat.name = spriteAsset.name + " Material";
            SetVersion(spriteAsset, "1.1.0");        // TMP_Asset.version setter is internal
            spriteAsset.spriteSheet = sheet;
            // spriteGlyphTable / spriteCharacterTable have internal setters; their getters
            // expose the live backing lists, so fill those in place.
            spriteAsset.spriteGlyphTable.Clear();
            spriteAsset.spriteGlyphTable.AddRange(glyphTable);
            spriteAsset.spriteCharacterTable.Clear();
            spriteAsset.spriteCharacterTable.AddRange(charTable);
            mat.SetTexture(ShaderUtilities.ID_MainTex, sheet);
            spriteAsset.material = mat;

            if (!reusing)
            {
                AssetDatabase.CreateAsset(spriteAsset, outputPath);
                AssetDatabase.AddObjectToAsset(sheet, spriteAsset);
                AssetDatabase.AddObjectToAsset(mat, spriteAsset);
            }
            // The sheet is only ever sampled on the GPU: store it non-readable, the way TMP
            // stores its static font atlases, so a player keeps no CPU-side copy of it.
            SetReadable(sheet, false);
            spriteAsset.UpdateLookupTables();
            EditorUtility.SetDirty(spriteAsset);
            EditorUtility.SetDirty(sheet);
            EditorUtility.SetDirty(mat);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(outputPath);

            // 4) Wire as the global default sprite asset.
            SetDefaultSpriteAsset(spriteAsset);
            return spriteAsset;
        }

        /// <summary>Nothing was baked, yet an earlier bake is still on disk — and it keeps costing
        /// memory while TMP uses it. Say so; deleting it is the author's call.</summary>
        private static void WarnIfLeftStale(string outputPath, string why)
        {
            var existing = AssetDatabase.LoadAssetAtPath<TMP_SpriteAsset>(outputPath);
            if (existing == null) return;
            var inUse = TMP_Settings.instance != null && TMP_Settings.defaultSpriteAsset == existing;
            Debug.LogWarning(
                $"[InlineSprite] {why}, so '{outputPath}' was not rebuilt and keeps the sprites of an " +
                "earlier bake" +
                (inUse
                    ? " — and it is still TextMeshPro's default sprite asset, loaded with TMP Settings. " +
                      "If inline sprites are no longer used, delete it and clear TMP Settings › " +
                      "Default Sprite Asset."
                    : "."));
        }

        /// <summary>
        /// A readable RGBA32 copy of the sprite's own pixels: <see cref="Sprite.rect"/> in the
        /// texture it was imported from. Never the packed atlas page that
        /// <see cref="Sprite.texture"/> / <see cref="Sprite.textureRect"/> lead to once a
        /// SpriteAtlas holding the sprite is packed: that page is compressed for the build target
        /// and keeps only what the sprite's mesh covers, so a glyph read from it would change size
        /// and pixels with the atlas's state on each machine. Uncompressed sources are copied
        /// exactly — on the CPU when the texture is readable, otherwise straight from its GPU copy,
        /// with no sampling. A compressed source can only be sampled: <paramref name="compressedAs"/>
        /// then names its format.
        /// </summary>
        private static Texture2D ReadSpritePixels(Sprite sprite, out string compressedAs)
        {
            var tex = UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(sprite, false);
            if (tex == null) tex = sprite.texture;
            var rect = sprite.rect;
            int x = Mathf.RoundToInt(rect.x), y = Mathf.RoundToInt(rect.y);
            int w = Mathf.RoundToInt(rect.width), h = Mathf.RoundToInt(rect.height);
            var format = tex.graphicsFormat;
            var compressed = GraphicsFormatUtility.IsCompressedFormat(format);
            compressedAs = compressed ? format.ToString() : null;

            Color32[] px = null;
            if (tex.isReadable)
                px = Crop(tex.GetPixels32(), tex.width, x, y, w, h);
            else if (!compressed && SystemInfo.supportsAsyncGPUReadback &&
                     SystemInfo.IsFormatSupported(format, GraphicsFormatUsage.ReadPixels))
                px = ReadBack(tex, x, y, w, h);

            var copy = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            if (px != null)
            {
                copy.SetPixels32(px);
                copy.Apply();
            }
            else
            {
                BlitInto(copy, tex, x, y);
            }
            return copy;
        }

        private static Color32[] Crop(Color32[] all, int width, int x, int y, int w, int h)
        {
            var px = new Color32[w * h];
            for (var row = 0; row < h; row++)
                System.Array.Copy(all, (y + row) * width + x, px, row * w, w);
            return px;
        }

        /// <summary>The texels themselves, from the GPU copy of a non-readable texture: no shader,
        /// no filtering, no colour-space conversion. <c>null</c> when the readback fails.</summary>
        private static Color32[] ReadBack(Texture2D tex, int x, int y, int w, int h)
        {
            var req = AsyncGPUReadback.Request(tex, 0, x, w, y, h, 0, 1, TextureFormat.RGBA32);
            req.WaitForCompletion();
            return req.hasError ? null : req.GetData<Color32>().ToArray();
        }

        /// <summary>Last resort, for a compressed or otherwise unreadable source: draw it into a
        /// render texture and read that back. Point-sampled, so each texel is taken whole and never
        /// mixed with a neighbour.</summary>
        private static void BlitInto(Texture2D copy, Texture2D tex, int x, int y)
        {
            var filter = tex.filterMode;
            var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
            var prev = RenderTexture.active;
            try
            {
                tex.filterMode = FilterMode.Point;
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                copy.ReadPixels(new Rect(x, y, copy.width, copy.height), 0, 0);
                copy.Apply();
            }
            finally
            {
                tex.filterMode = filter;
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        /// <summary>Flip a texture's serialized Read/Write flag, as TMP does for its static font
        /// atlases (<c>FontEngineEditorUtilities.SetAtlasTextureIsReadable</c>).</summary>
        private static void SetReadable(Texture2D texture, bool readable)
        {
            if (texture.isReadable == readable) return;
            var so = new SerializedObject(texture);
            var prop = so.FindProperty("m_IsReadable");
            if (prop == null) return;
            prop.boolValue = readable;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>Return the existing asset only when it has exactly the shape this builder
        /// writes — a <see cref="TMP_SpriteAsset"/> main object plus one <c>Texture2D</c> and
        /// one <c>Material</c> sub-asset. Missing, wrong type, or carrying anything else
        /// (stale sub-assets from an older version) yields <c>null</c>, and the caller
        /// rebuilds from scratch rather than patching an asset it does not understand.</summary>
        private static TMP_SpriteAsset LoadReusable(string path, out Texture2D sheet, out Material material)
        {
            sheet = null;
            material = null;
            var main = AssetDatabase.LoadAssetAtPath<TMP_SpriteAsset>(path);
            if (main == null) return null;

            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (o == main) continue;
                if (o is Texture2D t && sheet == null) { sheet = t; continue; }
                if (o is Material m && material == null) { material = m; continue; }
                sheet = null;                        // duplicate or foreign sub-asset
                material = null;
                return null;
            }

            if (sheet != null && material != null) return main;
            sheet = null;
            material = null;
            return null;
        }

        // TMP_Asset.version has an internal setter, so set the backing field via SerializedObject.
        private static void SetVersion(TMP_SpriteAsset asset, string version)
        {
            var so = new SerializedObject(asset);
            var prop = so.FindProperty("m_Version");
            if (prop != null) { prop.stringValue = version; so.ApplyModifiedPropertiesWithoutUndo(); }
        }

        private static void SetDefaultSpriteAsset(TMP_SpriteAsset asset)
        {
            var settings = TMP_Settings.instance;
            if (settings == null) return;
            var so = new SerializedObject(settings);
            var prop = so.FindProperty("m_defaultSpriteAsset");
            if (prop != null) { prop.objectReferenceValue = asset; so.ApplyModifiedPropertiesWithoutUndo(); }
        }

        private static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder)) return;
            var parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
