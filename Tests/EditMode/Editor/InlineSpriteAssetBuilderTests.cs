using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace PromptUGUI.Tests.Editor
{
    public class InlineSpriteAssetBuilderTests
    {
        // ── Fixture ─────────────────────────────────────────────────────────────

        private const string TestRoot = "Assets/__test_inlinesprite__";
        private const string SetsFolder = TestRoot + "/sets";
        private const string OutFolder = TestRoot + "/out";
        private const string OutPath = OutFolder + "/InlineSprites.asset";

        private static readonly Color32 Red = new Color32(255, 0, 0, 255);
        private static readonly Color32 Green = new Color32(0, 255, 0, 255);
        private static readonly Color32 Blue = new Color32(0, 0, 255, 255);

        private readonly List<Object> _dummies = new List<Object>();
        private TMPro.TMP_SpriteAsset _origDefaultSpriteAsset;

        [SetUp]
        public void SetUp()
        {
            _origDefaultSpriteAsset = TMPro.TMP_Settings.defaultSpriteAsset;
        }

        [TearDown]
        public void Teardown()
        {
            // Generate() rewrites the HOST project's TMP default sprite asset. Restore the
            // captured original before deleting the temp asset so nothing is left referencing
            // a deleted asset (harmless no-op for the pure tests that never call Generate).
            var settings = TMPro.TMP_Settings.instance;
            if (settings != null)
            {
                var so = new SerializedObject(settings);
                var prop = so.FindProperty("m_defaultSpriteAsset");
                if (prop != null)
                {
                    prop.objectReferenceValue = _origDefaultSpriteAsset;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
            }

            foreach (var o in _dummies)
                if (o != null) Object.DestroyImmediate(o);
            _dummies.Clear();
            if (AssetDatabase.IsValidFolder(TestRoot)) AssetDatabase.DeleteAsset(TestRoot);
            AssetDatabase.SaveAssets();
        }

        private Sprite Dummy()
        {
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(.5f, .5f), 4f);
            _dummies.Add(sprite);
            _dummies.Add(tex);
            return sprite;
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            var slash = folder.LastIndexOf('/');
            var parent = folder.Substring(0, slash);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, folder.Substring(slash + 1));
        }

        private static string SourceFolder(string set)
        {
            var folder = $"{TestRoot}/src_{set}";
            EnsureFolder(folder);
            return folder;
        }

        private static string WriteSpritePng(string folder, string name) =>
            WriteSpritePng(folder, name, Red);

        private static string WriteSpritePng(string folder, string name, Color32 color)
        {
            EnsureFolder(folder);
            var tex = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            var px = new Color32[64];
            for (var i = 0; i < px.Length; i++) px[i] = color;
            tex.SetPixels32(px); tex.Apply();
            var path = $"{folder}/{name}.png";
            System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
            AssetDatabase.ImportAsset(path);
            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            ti.textureType = TextureImporterType.Sprite;
            ti.spriteImportMode = SpriteImportMode.Single;
            ti.SaveAndReimport();
            Object.DestroyImmediate(tex);
            return path;
        }

        /// <summary>The fixture's sets are left UNFLAGGED and saved outside their source folders.
        /// The host editor may have "Auto-sync Atlases on Save" on, which queues a project-wide
        /// inline rebuild — writing the project's real InlineSprites.asset — whenever a flagged
        /// set's folder sees an import. Generate() bakes the sets it is handed whatever their
        /// flag says, so the tests lose nothing.</summary>
        private static SpriteSet MakeSet(string setName, string folder, params string[] inlineNames)
        {
            EnsureFolder(SetsFolder);
            var set = ScriptableObject.CreateInstance<SpriteSet>();
            var so = new SerializedObject(set);
            so.FindProperty("setName").stringValue = setName;
            so.FindProperty("sourceFolder").objectReferenceValue =
                AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder);
            if (inlineNames.Length > 0)
            {
                var names = so.FindProperty("inlineNames");
                names.arraySize = inlineNames.Length;
                for (var i = 0; i < inlineNames.Length; i++)
                    names.GetArrayElementAtIndex(i).stringValue = inlineNames[i];
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.CreateAsset(set, $"{SetsFolder}/{setName}.asset");
            return set;
        }

        private static List<string> CharacterNames(TMPro.TMP_SpriteAsset asset) =>
            asset.spriteCharacterTable.Select(c => c.name).ToList();

        /// <summary>The sheet is stored non-readable, so read it back through the GPU — the way
        /// the builder reads its sources.</summary>
        private static Color32 PixelAt(Texture tex, int x, int y)
        {
            var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(tex, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var one = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            one.ReadPixels(new Rect(x, y, 1, 1), 0, 0);
            one.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            Color32 c = one.GetPixel(0, 0);
            Object.DestroyImmediate(one);
            return c;
        }

        private static Color32 GlyphCenter(TMPro.TMP_SpriteAsset asset, Texture sheet, string name)
        {
            var ch = asset.spriteCharacterTable.First(c => c.name == name);
            var r = asset.spriteGlyphTable.First(g => g.index == ch.glyphIndex).glyphRect;
            return PixelAt(sheet, r.x + r.width / 2, r.y + r.height / 2);
        }

        /// <summary>Drop the sheet held in memory, so the next load comes from the saved file.</summary>
        private static Texture2D ReloadSheet(string path)
        {
            foreach (var t in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Texture2D>())
                Resources.UnloadAsset(t);
            return AssetDatabase.LoadAllAssetsAtPath(path).OfType<Texture2D>().Single();
        }

        /// <summary>Every object in the asset, tagged with its local file ID — that ID is what
        /// `spriteSheet:` / `m_Material:` serialize as, so re-anchoring the sub-assets on each
        /// rebuild is exactly what churns the file in git.</summary>
        private static List<string> SubAssetIds(string path)
        {
            var ids = new List<string>();
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out _, out long localId);
                ids.Add($"{o.GetType().Name}:{localId}");
            }
            ids.Sort(System.StringComparer.Ordinal);
            return ids;
        }

        private static SpriteSet TwoGlyphSet()
        {
            var folder = SourceFolder("ui");
            WriteSpritePng(folder, "coin", Red);
            WriteSpritePng(folder, "smile", Green);
            return MakeSet("ui", folder);
        }

        // ── SpriteSet fields ────────────────────────────────────────────────────

        [Test]
        public void GenerateTmpSpriteAsset_defaults_false_and_reflects_serialized_value()
        {
            var set = ScriptableObject.CreateInstance<SpriteSet>();
            try
            {
                Assert.IsFalse(set.GenerateTmpSpriteAsset, "default must be false");

                var so = new SerializedObject(set);
                so.FindProperty("generateTmpSpriteAsset").boolValue = true;
                so.ApplyModifiedPropertiesWithoutUndo();

                Assert.IsTrue(set.GenerateTmpSpriteAsset);
            }
            finally { Object.DestroyImmediate(set); }
        }

        [Test]
        public void InlineNames_defaults_empty_and_reflects_serialized_value()
        {
            var set = ScriptableObject.CreateInstance<SpriteSet>();
            try
            {
                CollectionAssert.IsEmpty(set.InlineNames,
                    "an asset saved before the field existed must bake the whole set");

                var so = new SerializedObject(set);
                var names = so.FindProperty("inlineNames");
                names.arraySize = 2;
                names.GetArrayElementAtIndex(0).stringValue = "coin";
                names.GetArrayElementAtIndex(1).stringValue = "gem";
                so.ApplyModifiedPropertiesWithoutUndo();

                CollectionAssert.AreEqual(new[] { "coin", "gem" }, set.InlineNames);
            }
            finally { Object.DestroyImmediate(set); }
        }

        // ── SelectInlineCandidates (pure) ───────────────────────────────────────

        private InlineSpriteAssetBuilder.InlineSetSource Source(string set, params string[] bare)
        {
            var s = new InlineSpriteAssetBuilder.InlineSetSource { Set = set };
            foreach (var n in bare) s.Bare.Add((n, n, Dummy()));
            return s;
        }

        private static List<(string set, string name, Sprite sprite)> Select(
            out List<string> errors, out List<string> warnings,
            params InlineSpriteAssetBuilder.InlineSetSource[] sources)
        {
            errors = new List<string>();
            warnings = new List<string>();
            return InlineSpriteAssetBuilder.SelectInlineCandidates(sources, errors, warnings);
        }

        private static List<string> Names(List<(string set, string name, Sprite sprite)> picked) =>
            picked.ConvertAll(c => c.name);

        [Test]
        public void Select_without_inline_names_keeps_every_bare_name_in_collection_order()
        {
            var ui = Source("ui", "smile", "coin", "heart");
            var emoji = Source("emoji", "zzz", "aaa");
            var everything = ui.Bare.Select(b => ("ui", b.name, b.sprite))
                .Concat(emoji.Bare.Select(b => ("emoji", b.name, b.sprite)))
                .ToList();

            var picked = Select(out var errors, out var warnings, ui, emoji);

            CollectionAssert.IsEmpty(errors);
            CollectionAssert.IsEmpty(warnings);
            CollectionAssert.AreEqual(everything, picked,
                "without a list the merge must get exactly what it got before lists existed");
        }

        [Test]
        public void Select_with_inline_names_keeps_only_those_names()
        {
            var ui = Source("ui", "coin", "smile", "heart");
            ui.InlineNames = new[] { "heart" };

            var picked = Select(out var errors, out _, ui);

            CollectionAssert.IsEmpty(errors);
            CollectionAssert.AreEqual(new[] { "heart" }, Names(picked));
        }

        [Test]
        public void Select_matches_inline_names_ignoring_case_and_keeps_the_sets_spelling()
        {
            var ui = Source("ui", "Coin", "smile");
            ui.InlineNames = new[] { "COIN" };

            var picked = Select(out var errors, out _, ui);

            CollectionAssert.IsEmpty(errors);
            CollectionAssert.AreEqual(new[] { "Coin" }, Names(picked));
        }

        [Test]
        public void Select_ignores_the_order_repeats_and_blank_rows_of_inline_names()
        {
            var ui = Source("ui", "a", "b", "c", "d");
            ui.InlineNames = new[] { "c", " A ", "", "a", "C", "   ", "b" };

            var picked = Select(out var errors, out _, ui);

            CollectionAssert.IsEmpty(errors);
            CollectionAssert.AreEqual(new[] { "a", "b", "c" }, Names(picked),
                "collection order, each name once");
        }

        [Test]
        public void Select_treats_a_list_of_blank_rows_as_no_list()
        {
            var ui = Source("ui", "coin", "smile");
            ui.InlineNames = new[] { "", "   " };

            var picked = Select(out var errors, out _, ui);

            CollectionAssert.IsEmpty(errors);
            CollectionAssert.AreEqual(new[] { "coin", "smile" }, Names(picked));
        }

        [Test]
        public void Select_reports_an_inline_name_the_set_does_not_have()
        {
            var ui = Source("ui", "coin");
            ui.InlineNames = new[] { "gem" };

            Select(out var errors, out _, ui);

            Assert.AreEqual(1, errors.Count, string.Join("\n", errors));
            StringAssert.Contains("'ui'", errors[0]);
            StringAssert.Contains("'gem'", errors[0]);
        }

        [Test]
        public void Select_reports_a_path_form_inline_name()
        {
            var ui = Source("ui", "coin");
            ui.InlineNames = new[] { "Coins/coin" };

            Select(out var errors, out _, ui);

            Assert.AreEqual(1, errors.Count, string.Join("\n", errors));
            StringAssert.Contains("'ui'", errors[0]);
            StringAssert.Contains("'Coins/coin'", errors[0]);
        }

        [Test]
        public void Select_reports_an_inline_name_written_with_its_set_prefix()
        {
            var ui = Source("ui", "coin");
            ui.InlineNames = new[] { "ui:coin" };

            Select(out var errors, out _, ui);

            Assert.AreEqual(1, errors.Count, string.Join("\n", errors));
            StringAssert.Contains("'ui:coin'", errors[0]);
        }

        [Test]
        public void Select_reports_an_inline_name_two_files_of_the_set_share()
        {
            var ui = Source("ui", "coin");
            ui.Ambiguous["heart"] = new List<string> { "A/heart", "B/heart" };
            ui.InlineNames = new[] { "heart" };

            Select(out var errors, out _, ui);

            Assert.AreEqual(1, errors.Count, string.Join("\n", errors));
            StringAssert.Contains("'ui'", errors[0]);
            StringAssert.Contains("'heart'", errors[0]);
            StringAssert.Contains("A/heart", errors[0]);
            StringAssert.Contains("B/heart", errors[0]);
        }

        [Test]
        public void Select_reports_an_inline_name_matching_case_variants_in_the_set()
        {
            var ui = new InlineSpriteAssetBuilder.InlineSetSource { Set = "ui", InlineNames = new[] { "COIN" } };
            ui.Bare.Add(("coin", "A/coin", Dummy()));
            ui.Bare.Add(("Coin", "B/Coin", Dummy()));

            Select(out var errors, out _, ui);

            Assert.AreEqual(1, errors.Count, string.Join("\n", errors));
            StringAssert.Contains("'COIN'", errors[0]);
            StringAssert.Contains("A/coin", errors[0]);
            StringAssert.Contains("B/Coin", errors[0]);
        }

        [Test]
        public void Select_leaves_out_case_variants_within_a_set_with_a_warning()
        {
            var ui = new InlineSpriteAssetBuilder.InlineSetSource { Set = "ui" };
            ui.Bare.Add(("coin", "A/coin", Dummy()));
            ui.Bare.Add(("smile", "smile", Dummy()));
            ui.Bare.Add(("Coin", "B/Coin", Dummy()));

            var picked = Select(out var errors, out var warnings, ui);

            CollectionAssert.IsEmpty(errors);
            CollectionAssert.AreEqual(new[] { "smile" }, Names(picked),
                "TMP cannot tell coin from Coin, so neither may be baked");
            Assert.AreEqual(1, warnings.Count, string.Join("\n", warnings));
            StringAssert.Contains("'ui'", warnings[0]);
            StringAssert.Contains("A/coin", warnings[0]);
            StringAssert.Contains("B/Coin", warnings[0]);
        }

        [Test]
        public void Select_warns_about_a_name_two_files_share_when_baking_the_whole_set()
        {
            var ui = Source("ui", "coin");
            ui.Ambiguous["heart"] = new List<string> { "A/heart", "B/heart" };

            var picked = Select(out var errors, out var warnings, ui);

            CollectionAssert.IsEmpty(errors);
            CollectionAssert.AreEqual(new[] { "coin" }, Names(picked));
            Assert.AreEqual(1, warnings.Count, string.Join("\n", warnings));
            StringAssert.Contains("A/heart", warnings[0]);
        }

        [Test]
        public void Select_counts_a_case_variant_of_a_name_two_files_share_as_ambiguous()
        {
            var ui = new InlineSpriteAssetBuilder.InlineSetSource { Set = "ui" };
            ui.Bare.Add(("Heart", "C/Heart", Dummy()));
            ui.Ambiguous["heart"] = new List<string> { "A/heart", "B/heart" };

            var picked = Select(out var errors, out var warnings, ui);

            CollectionAssert.IsEmpty(errors);
            CollectionAssert.IsEmpty(picked, "three files answer to the same TMP name");
            Assert.AreEqual(1, warnings.Count, string.Join("\n", warnings));
            StringAssert.Contains("C/Heart", warnings[0]);
        }

        [Test]
        public void Select_does_not_warn_about_ambiguous_names_a_list_leaves_out()
        {
            var ui = new InlineSpriteAssetBuilder.InlineSetSource { Set = "ui", InlineNames = new[] { "smile" } };
            ui.Bare.Add(("coin", "A/coin", Dummy()));
            ui.Bare.Add(("Coin", "B/Coin", Dummy()));
            ui.Bare.Add(("smile", "smile", Dummy()));

            var picked = Select(out var errors, out var warnings, ui);

            CollectionAssert.IsEmpty(errors);
            CollectionAssert.IsEmpty(warnings);
            CollectionAssert.AreEqual(new[] { "smile" }, Names(picked));
        }

        [Test]
        public void Select_reports_two_sets_sharing_a_setName()
        {
            Select(out var errors, out _, Source("ui", "coin"), Source("ui", "smile"));

            Assert.AreEqual(1, errors.Count, string.Join("\n", errors));
            StringAssert.Contains("'ui'", errors[0]);
        }

        // ── BuildInlineGlyphTable (pure) ────────────────────────────────────────

        [Test]
        public void BuildInlineGlyphTable_merges_distinct_names_across_sets()
        {
            var candidates = new List<(string set, string name, Sprite sprite)>
            {
                ("ui", "coin", Dummy()),
                ("emoji", "smile", Dummy()),
            };

            var glyphs = InlineSpriteAssetBuilder.BuildInlineGlyphTable(candidates, out var collisions);

            Assert.IsEmpty(collisions);
            CollectionAssert.AreEquivalent(
                new[] { "coin", "smile" }, glyphs.ConvertAll(g => g.name));
        }

        [Test]
        public void BuildInlineGlyphTable_reports_cross_set_name_collision()
        {
            var candidates = new List<(string set, string name, Sprite sprite)>
            {
                ("ui", "heart", Dummy()),
                ("emoji", "heart", Dummy()),
            };

            LogAssert.Expect(LogType.Error,
                new Regex("glyph name collision.*'heart'.*'ui'.*'heart'.*'emoji'"));
            var glyphs = InlineSpriteAssetBuilder.BuildInlineGlyphTable(candidates, out var collisions);

            Assert.That(collisions, Does.Contain("heart"));
            Assert.IsEmpty(glyphs, "no glyphs emitted when a collision aborts the merge");
        }

        [Test]
        public void BuildInlineGlyphTable_treats_names_differing_only_in_case_as_one_name()
        {
            var candidates = new List<(string set, string name, Sprite sprite)>
            {
                ("ui", "coin", Dummy()),
                ("emoji", "Coin", Dummy()),
            };

            LogAssert.Expect(LogType.Error,
                new Regex("glyph name collision.*'coin'.*'ui'.*'Coin'.*'emoji'"));
            var glyphs = InlineSpriteAssetBuilder.BuildInlineGlyphTable(candidates, out var collisions);

            CollectionAssert.IsNotEmpty(collisions);
            Assert.IsEmpty(glyphs, "TMP finds both by one name: the merge must abort");
        }

        [Test]
        public void BuildInlineGlyphTable_folds_names_the_way_TMP_hashes_them()
        {
            // TMP's ToUpperFast maps ' " \ and control characters to '-', not only case.
            var candidates = new List<(string set, string name, Sprite sprite)>
            {
                ("ui", "it's", Dummy()),
                ("emoji", "it-s", Dummy()),
            };

            LogAssert.Expect(LogType.Error, new Regex("glyph name collision"));
            var glyphs = InlineSpriteAssetBuilder.BuildInlineGlyphTable(candidates, out var collisions);

            CollectionAssert.IsNotEmpty(collisions);
            Assert.IsEmpty(glyphs);
        }

        [Test]
        public void BuildInlineGlyphTable_keeps_non_ascii_case_variants_apart_like_TMP()
        {
            // TMP folds ASCII only: É and é are two names to it.
            var candidates = new List<(string set, string name, Sprite sprite)>
            {
                ("ui", "É", Dummy()),
                ("emoji", "é", Dummy()),
            };

            var glyphs = InlineSpriteAssetBuilder.BuildInlineGlyphTable(candidates, out var collisions);

            CollectionAssert.IsEmpty(collisions);
            Assert.AreEqual(2, glyphs.Count);
        }

        [Test]
        public void Collision_check_sees_only_the_names_that_are_baked()
        {
            var a = Source("a", "gem", "coin");
            a.InlineNames = new[] { "gem" };
            var b = Source("b", "Coin");

            var picked = Select(out var errors, out _, a, b);
            var glyphs = InlineSpriteAssetBuilder.BuildInlineGlyphTable(picked, out var collisions);

            CollectionAssert.IsEmpty(errors);
            CollectionAssert.IsEmpty(collisions, "set a leaves its coin out, so it cannot clash with b's Coin");
            CollectionAssert.AreEqual(new[] { "gem", "Coin" }, glyphs.ConvertAll(g => g.name));
        }

        // ── Collecting from a source folder ─────────────────────────────────────

        [Test]
        public void CollectCandidates_returns_bare_names_of_the_set()
        {
            var set = TwoGlyphSet();

            var candidates = InlineSpriteAssetBuilder.CollectCandidates(new[] { set });

            CollectionAssert.AreEquivalent(new[] { "coin", "smile" }, candidates.ConvertAll(c => c.name));
            Assert.That(candidates.TrueForAll(c => c.set == "ui"));
        }

        [Test]
        public void CollectSources_reports_a_name_two_subfolders_share_as_ambiguous()
        {
            var folder = SourceFolder("ui");
            WriteSpritePng(folder + "/A", "heart");
            WriteSpritePng(folder + "/B", "heart");
            WriteSpritePng(folder + "/A", "coin");
            var set = MakeSet("ui", folder, "coin");

            var src = InlineSpriteAssetBuilder.CollectSources(new[] { set }).Single();

            Assert.AreEqual("ui", src.Set);
            CollectionAssert.AreEqual(new[] { "coin" }, src.Bare.ConvertAll(b => b.name));
            Assert.AreEqual("A/coin", src.Bare[0].path);
            CollectionAssert.AreEquivalent(new[] { "A/heart", "B/heart" }, src.Ambiguous["heart"]);
            CollectionAssert.AreEqual(new[] { "coin" }, src.InlineNames);
        }

        // ── Generate ────────────────────────────────────────────────────────────

        [Test]
        public void Generate_creates_sprite_asset_with_expected_characters_and_sets_tmp_default()
        {
            var set = TwoGlyphSet();

            var asset = InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath);

            Assert.IsNotNull(asset);
            CollectionAssert.AreEquivalent(new[] { "coin", "smile" }, CharacterNames(asset));
            Assert.AreEqual(asset.spriteCharacterTable.Count, asset.spriteGlyphTable.Count);
            Assert.IsNotNull(asset.spriteSheet, "must have a packed texture");
            Assert.AreSame(asset, TMPro.TMP_Settings.defaultSpriteAsset);
        }

        [Test]
        public void Generate_returns_null_when_no_glyphs()
        {
            Assert.IsNull(InlineSpriteAssetBuilder.Generate(
                new SpriteSet[0], $"{TestRoot}/none.asset"));
        }

        [Test]
        public void Generate_bakes_only_the_inline_names_of_a_set()
        {
            var folder = SourceFolder("ui");
            WriteSpritePng(folder, "coin");
            WriteSpritePng(folder, "smile");
            WriteSpritePng(folder, "heart");
            var set = MakeSet("ui", folder, "SMILE");

            var asset = InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath, out var failed);

            Assert.IsFalse(failed);
            Assert.IsNotNull(asset);
            CollectionAssert.AreEqual(new[] { "smile" }, CharacterNames(asset));
        }

        [Test]
        public void Generate_writes_nothing_and_fails_when_an_inline_name_is_wrong()
        {
            var folder = SourceFolder("ui");
            WriteSpritePng(folder, "coin");
            var set = MakeSet("ui", folder, "gem");

            LogAssert.Expect(LogType.Error, new Regex(@"not rebuilt[\s\S]*'ui'[\s\S]*'gem'"));
            var asset = InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath, out var failed);

            Assert.IsNull(asset);
            Assert.IsTrue(failed, "an author error must be reported as a failure (the build hook stops on it)");
            Assert.IsFalse(System.IO.File.Exists(OutPath), "nothing may be written");
        }

        [Test]
        public void Generate_keeps_no_reference_to_the_source_sprites()
        {
            var folder = SourceFolder("ui");
            var coin = WriteSpritePng(folder, "coin");
            var smile = WriteSpritePng(folder, "smile");
            var set = MakeSet("ui", folder);

            var asset = InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath);

            Assert.That(asset.spriteGlyphTable.All(g => g.sprite == null),
                "a glyph pointing back at its source drags that sprite, and the texture it is drawn " +
                "from, into everything TMP Settings loads");
            var deps = AssetDatabase.GetDependencies(OutPath, false);
            CollectionAssert.DoesNotContain(deps, coin);
            CollectionAssert.DoesNotContain(deps, smile);
        }

        [Test]
        public void Generate_saves_a_sheet_that_is_not_readable_and_keeps_its_pixels()
        {
            var set = TwoGlyphSet();

            var asset = InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath);

            Assert.IsFalse(((Texture2D)asset.spriteSheet).isReadable,
                "a readable sheet keeps a second, CPU-side copy in a player");
            var sheet = ReloadSheet(OutPath);
            Assert.IsFalse(sheet.isReadable);
            Assert.AreEqual(Red, GlyphCenter(asset, sheet, "coin"));
            Assert.AreEqual(Green, GlyphCenter(asset, sheet, "smile"));
        }

        [Test]
        public void Generate_after_a_source_changed_rewrites_the_sheet_in_place()
        {
            var set = TwoGlyphSet();
            Assert.IsNotNull(InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath));
            var before = SubAssetIds(OutPath);

            WriteSpritePng(SourceFolder("ui"), "coin", Blue);
            var asset = InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath);

            CollectionAssert.AreEqual(before, SubAssetIds(OutPath), "rewritten in place, not re-created");
            var sheet = ReloadSheet(OutPath);
            Assert.IsFalse(sheet.isReadable);
            Assert.AreEqual(Blue, GlyphCenter(asset, sheet, "coin"), "the new pixels must land in the saved sheet");
            Assert.AreEqual(Green, GlyphCenter(asset, sheet, "smile"));
        }

        [Test]
        public void Generate_upgrades_an_asset_written_by_an_earlier_version_in_place()
        {
            var folder = SourceFolder("ui");
            var paths = new Dictionary<string, string>
            {
                ["coin"] = WriteSpritePng(folder, "coin", Red),
                ["smile"] = WriteSpritePng(folder, "smile", Green),
            };
            var set = MakeSet("ui", folder);
            var asset = InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath);

            // What earlier versions wrote: a readable sheet, each glyph pointing at its source.
            var old = new SerializedObject(asset.spriteSheet);
            old.FindProperty("m_IsReadable").boolValue = true;
            old.ApplyModifiedPropertiesWithoutUndo();
            foreach (var ch in asset.spriteCharacterTable)
                asset.spriteGlyphTable.First(g => g.index == ch.glyphIndex).sprite =
                    AssetDatabase.LoadAssetAtPath<Sprite>(paths[ch.name]);
            EditorUtility.SetDirty(asset.spriteSheet);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            Assert.IsTrue(((Texture2D)asset.spriteSheet).isReadable, "fixture: the sheet must start readable");
            var before = SubAssetIds(OutPath);

            asset = InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath);

            CollectionAssert.AreEqual(before, SubAssetIds(OutPath), "upgraded in place, not re-created");
            Assert.That(asset.spriteGlyphTable.All(g => g.sprite == null));
            var sheet = ReloadSheet(OutPath);
            Assert.IsFalse(sheet.isReadable);
            Assert.AreEqual(Red, GlyphCenter(asset, sheet, "coin"));
            Assert.AreEqual(Green, GlyphCenter(asset, sheet, "smile"));
        }

        // ── In-place reuse (no churn in git) ───────────────────────────────────

        [Test]
        public void Generate_twice_keeps_sub_asset_local_file_ids_stable()
        {
            var set = TwoGlyphSet();

            Assert.IsNotNull(InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath));
            var before = SubAssetIds(OutPath);
            Assert.AreEqual(3, before.Count,
                "fixture: the asset must hold exactly sprite asset + atlas texture + material");

            Assert.IsNotNull(InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath));
            var after = SubAssetIds(OutPath);

            CollectionAssert.AreEqual(before, after,
                "a rebuild from unchanged sources must reuse the sub-assets, not re-anchor them");
        }

        [Test]
        public void Generate_twice_leaves_the_asset_file_byte_identical()
        {
            var set = TwoGlyphSet();

            InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath);
            var before = System.IO.File.ReadAllBytes(OutPath);
            Assert.Greater(before.Length, 0, "fixture: the asset must have been written to disk");

            InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath);
            var after = System.IO.File.ReadAllBytes(OutPath);

            CollectionAssert.AreEqual(before, after,
                "rebuilding unchanged sources must not produce a git diff");
        }

        [Test]
        public void Generate_rebuilds_from_scratch_when_the_existing_asset_has_a_foreign_shape()
        {
            var set = TwoGlyphSet();

            // A plain ScriptableObject squatting on the output path: not a TMP_SpriteAsset,
            // and carrying no sub-assets.
            EnsureFolder(OutFolder);
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<SpriteSet>(), OutPath);

            var asset = InlineSpriteAssetBuilder.Generate(new[] { set }, OutPath);

            Assert.IsNotNull(asset, "an unusable existing asset must be replaced, not aborted on");
            Assert.AreEqual(3, SubAssetIds(OutPath).Count);
        }
    }
}
