using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Editor;
using UnityEditor;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.U2D;

namespace PromptUGUI.Tests.Editor
{
    /// <summary>
    /// Which atlas file SpriteSync writes, and how a V1 one is moved to V2.
    ///
    /// A project in a Sprite Atlas V2 mode packs <c>.spriteatlasv2</c> files on import. A V1
    /// <c>.spriteatlas</c> there is packed only by an explicit pack or by a build, into a cache
    /// that belongs to one machine's Library: where that cache is missing, the editor draws every
    /// sprite from its own texture. The tests name the format explicitly rather than follow the
    /// host project's Sprite Packer mode: a V2 atlas is created, read back and upgraded the same
    /// way under every mode (only whether Unity packs it differs).
    ///
    /// A set is looked up again (<see cref="LoadSet"/>) after anything that packs a V1 atlas:
    /// that makes Unity unload the unmodified assets only C# refers to, and a ScriptableObject
    /// held in a local does not come back by itself.
    /// </summary>
    public class SpriteAtlasFormatTests
    {
        private const string TestRoot = "Assets/__test_atlasformat__";

        // The name Unity gives the settings of an atlas inspector's Default tab.
        private const string DefaultPlatform = "DefaultTexturePlatform";

        [SetUp]
        public void Setup()
        {
            if (!AssetDatabase.IsValidFolder(TestRoot))
                AssetDatabase.CreateFolder("Assets", "__test_atlasformat__");
        }

        [TearDown]
        public void Teardown()
        {
            AssetDatabase.DeleteAsset(TestRoot);
        }

        [TestCase(SpritePackerMode.Disabled, false)]
        [TestCase(SpritePackerMode.BuildTimeOnlyAtlas, false)]
#pragma warning disable CS0618   // a V1 mode, obsolete in Unity 7; the syncer still has to read it
        [TestCase(SpritePackerMode.AlwaysOnAtlas, false)]
#pragma warning restore CS0618
        [TestCase(SpritePackerMode.SpriteAtlasV2, true)]
        [TestCase(SpritePackerMode.SpriteAtlasV2Build, true)]
        public void The_atlas_format_follows_the_sprite_packer_mode(SpritePackerMode mode, bool v2)
        {
            Assert.AreEqual(v2, SpriteAtlasSyncer.UsesAtlasV2(mode));
        }

        // ---- creating ----

        [Test]
        public void A_new_atlas_in_a_v2_project_is_a_spriteatlasv2_file()
        {
            var atlas = SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("fmtv2", MakeFolder("src_v2")), v2: true);

            Assert.IsNotNull(atlas);
            var path = AssetDatabase.GetAssetPath(atlas);
            Assert.AreEqual($"{TestRoot}/fmtv2.spriteatlasv2", path);
            Assert.IsInstanceOf<SpriteAtlasImporter>(AssetImporter.GetAtPath(path));
            Assert.AreEqual(atlas, LoadSet("fmtv2").Atlas, "the set points at the new atlas");
            Assert.IsFalse(File.Exists($"{TestRoot}/fmtv2.spriteatlas"), "no V1 file beside it");
        }

        [Test]
        public void A_new_atlas_in_a_v1_project_is_still_a_spriteatlas_file()
        {
            var atlas = SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("fmtv1", MakeFolder("src_v1")), v2: false);

            Assert.IsNotNull(atlas);
            Assert.AreEqual($"{TestRoot}/fmtv1.spriteatlas", AssetDatabase.GetAssetPath(atlas));
            Assert.AreEqual(atlas, LoadSet("fmtv1").Atlas);
        }

        [Test]
        public void A_new_v2_atlas_packs_without_rotation_or_tight_packing()
        {
            // Same rule as a V1 atlas (spec 2026-09-02 §4.5): blur / glow clamp their samples to
            // the sprite's own rectangle. In V2 the settings live on the importer.
            var atlas = SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("fmtpack", MakeFolder("src_pack")), v2: true);

            var importer = (SpriteAtlasImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(atlas));
            Assert.IsFalse(importer.packingSettings.enableRotation, "enableRotation");
            Assert.IsFalse(importer.packingSettings.enableTightPacking, "enableTightPacking");
        }

        [Test]
        public void A_new_v2_atlas_takes_the_filter_mode_of_the_first_source_texture()
        {
            var folder = MakeFolder("src_filter");
            MakeSprite($"{folder}/a.png", FilterMode.Point);

            var atlas = SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("fmtfilter", folder), v2: true);

            var importer = (SpriteAtlasImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(atlas));
            Assert.AreEqual(FilterMode.Point, importer.textureSettings.filterMode);
        }

        [Test]
        public void An_unsafe_v2_atlas_is_reported_like_a_v1_one()
        {
            var path = AssetDatabase.GetAssetPath(
                SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("fmtunsafe", MakeFolder("src_unsafe")), v2: true));
            var importer = (SpriteAtlasImporter)AssetImporter.GetAtPath(path);
            var ps = importer.packingSettings;
            ps.enableRotation = true;
            importer.packingSettings = ps;
            importer.SaveAndReimport();

            LogAssert.Expect(LogType.Warning, new Regex("fmtunsafe.*enableRotation"));
            SpriteAtlasSyncer.WarnIfPackingUnsafe("fmtunsafe", AssetDatabase.LoadAssetAtPath<SpriteAtlas>(path));
        }

        [Test]
        public void A_set_that_lost_its_atlas_reference_takes_back_the_atlas_beside_it()
        {
            // Unity's own V1 → V2 migration (Project Settings › Editor › Sprite Atlas › Mode) keeps
            // the file name and gives the asset a new GUID, so every reference to the old atlas
            // reads null afterwards. Making a second atlas then would pack each sprite twice.
            var folder = MakeFolder("src_lost");
            var sprite = MakeSprite($"{folder}/a.png");
            var first = SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("lost", folder), v2: true);
            SpriteAtlasSyncer.UpdateAtlas(first, new[] { sprite });
            var path = AssetDatabase.GetAssetPath(first);
            SetAtlasReference("lost", null);
            Assume.That(LoadSet("lost").Atlas == null, "fixture: the reference is gone");

            var again = SpriteAtlasSyncer.EnsureAtlasAsset(LoadSet("lost"), v2: true);

            Assert.AreEqual(path, AssetDatabase.GetAssetPath(again));
            Assert.AreEqual(path, AssetDatabase.GetAssetPath(LoadSet("lost").Atlas));
            CollectionAssert.AreEqual(new Object[] { sprite }, V2Packables(path),
                "the atlas was taken back as it was, not written anew");
        }

        [Test]
        public void A_v1_atlas_beside_the_set_is_taken_back_rather_than_shadowed_by_a_v2_one()
        {
            SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("shadow", MakeFolder("src_shadow")), v2: false);
            SetAtlasReference("shadow", null);

            var again = SpriteAtlasSyncer.EnsureAtlasAsset(LoadSet("shadow"), v2: true);

            Assert.AreEqual($"{TestRoot}/shadow.spriteatlas", AssetDatabase.GetAssetPath(again));
            Assert.IsFalse(File.Exists($"{TestRoot}/shadow.spriteatlasv2"));
        }

        // ---- syncing ----

        [Test]
        public void A_sync_in_a_v2_project_creates_and_fills_a_v2_atlas()
        {
            var folder = MakeFolder("src_syncv2");
            var sprite = MakeSprite($"{folder}/a.png");

            SpriteAtlasSyncer.SyncAll(new[] { MakeSet("syncv2", folder, "a") }, v2: true);

            var set = LoadSet("syncv2");
            Assert.AreEqual($"{TestRoot}/syncv2.spriteatlasv2", AssetDatabase.GetAssetPath(set.Atlas));
            CollectionAssert.AreEqual(new Object[] { sprite }, V2Packables($"{TestRoot}/syncv2.spriteatlasv2"));
            Assert.That(Keys(set), Does.Contain("a"));
        }

        [Test]
        public void A_sync_in_a_v1_project_creates_and_fills_a_v1_atlas()
        {
            var folder = MakeFolder("src_syncv1");
            var sprite = MakeSprite($"{folder}/a.png");

            SpriteAtlasSyncer.SyncAll(new[] { MakeSet("syncv1", folder, "a") }, v2: false);

            var set = LoadSet("syncv1");
            Assert.AreEqual($"{TestRoot}/syncv1.spriteatlas", AssetDatabase.GetAssetPath(set.Atlas));
#pragma warning disable CS0618   // reading a V1 atlas, obsolete in Unity 7
            CollectionAssert.AreEqual(new Object[] { sprite }, set.Atlas.GetPackables());
#pragma warning restore CS0618
            Assert.That(Keys(set), Does.Contain("a"));
        }

        [Test]
        public void A_sync_reaches_the_sets_after_one_whose_v1_atlas_was_packed()
        {
            // Packing a V1 atlas makes Unity unload the sets still waiting in the list. They were
            // then taken for missing and skipped without a word, so one sync brought only the
            // first changed set up to date.
            var first = MakeFolder("src_first");
            MakeSprite($"{first}/a.png");
            var second = MakeFolder("src_second");
            MakeSprite($"{second}/b.png");
            var sets = new[] { MakeSet("first", first, "a"), MakeSet("second", second, "b") };

            SpriteAtlasSyncer.SyncAll(sets, v2: false);

            Assert.That(Keys(LoadSet("first")), Does.Contain("a"));
            Assert.That(Keys(LoadSet("second")), Does.Contain("b"), "the set after the packed one");
            Assert.IsTrue(LoadSet("second").Atlas != null, "and it has its atlas");
        }

        [Test]
        public void A_sync_reports_a_v1_atlas_in_a_v2_project()
        {
            SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("legacy", MakeFolder("src_legacy")), v2: false);

            LogAssert.Expect(LogType.Warning, new Regex("legacy.*Upgrade Atlases to V2"));
            SpriteAtlasSyncer.SyncAll(new[] { LoadSet("legacy") }, v2: true);

            Assert.AreEqual($"{TestRoot}/legacy.spriteatlas", AssetDatabase.GetAssetPath(LoadSet("legacy").Atlas),
                "reported, not converted: a sync also runs unattended");
        }

        [Test]
        public void A_sync_does_not_report_a_v1_atlas_in_a_v1_project()
        {
            SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("legacyok", MakeFolder("src_legacyok")), v2: false);

            var warnings = WarningsDuring(
                () => SpriteAtlasSyncer.SyncAll(new[] { LoadSet("legacyok") }, v2: false));

            Assert.That(warnings, Has.None.Contains("Upgrade Atlases to V2"));
        }

        [Test]
        public void A_sync_does_not_report_a_v2_atlas()
        {
            var set = MakeSet("modern", MakeFolder("src_modern"));

            var warnings = WarningsDuring(() => SpriteAtlasSyncer.SyncAll(new[] { set }, v2: true));

            Assert.That(warnings, Has.None.Contains("Upgrade Atlases to V2"));
        }

        // ---- upgrading ----

        [Test]
        public void Upgrading_converts_the_atlas_in_place()
        {
            var folder = MakeFolder("src_up");
            var sprite = MakeSprite($"{folder}/a.png");
            var v1 = SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("up", folder), v2: false);
            SpriteAtlasSyncer.UpdateAtlas(v1, new[] { sprite });
            // What an author may have set by hand in the atlas inspector.
            var packing = v1.GetPackingSettings();
            packing.padding = 8;
            v1.SetPackingSettings(packing);
            var texture = v1.GetTextureSettings();
            texture.generateMipMaps = true;
            texture.filterMode = FilterMode.Point;
            v1.SetTextureSettings(texture);
            var fallback = v1.GetPlatformSettings(DefaultPlatform);
            fallback.maxTextureSize = 1024;
            fallback.textureCompression = TextureImporterCompression.Uncompressed;
            v1.SetPlatformSettings(fallback);
            var standalone = v1.GetPlatformSettings("Standalone");
            standalone.overridden = true;
            standalone.maxTextureSize = 512;
            v1.SetPlatformSettings(standalone);
            v1.SetIncludeInBuild(false);
            EditorUtility.SetDirty(v1);
            AssetDatabase.SaveAssets();
            var v1Path = AssetDatabase.GetAssetPath(v1);
            var guid = AssetDatabase.AssetPathToGUID(v1Path);

            var converted = SpriteAtlasSyncer.UpgradeAtlasesToV2(new[] { LoadSet("up") });

            Assert.AreEqual(1, converted);
            var v2Path = $"{TestRoot}/up.spriteatlasv2";
            Assert.IsFalse(File.Exists(v1Path), "the V1 file is gone");
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(v2Path),
                "same GUID: Addressables entries and labels on the atlas stay valid");

            var set = LoadSet("up");
            Assert.AreEqual(v2Path, AssetDatabase.GetAssetPath(set.Atlas), "the set points at the converted atlas");
            Assert.IsFalse(EditorUtility.IsDirty(set), "and that is saved");

            var importer = (SpriteAtlasImporter)AssetImporter.GetAtPath(v2Path);
            Assert.AreEqual(8, importer.packingSettings.padding);
            Assert.IsTrue(importer.textureSettings.generateMipMaps);
            Assert.AreEqual(FilterMode.Point, importer.textureSettings.filterMode);
            Assert.IsFalse(importer.includeInBuild);
            var after = importer.GetPlatformSettings("Standalone");
            Assert.IsTrue(after.overridden, "the Standalone override");
            Assert.AreEqual(512, after.maxTextureSize);
            after = importer.GetPlatformSettings(DefaultPlatform);
            Assert.AreEqual(1024, after.maxTextureSize, "the Default tab's max size");
            Assert.AreEqual(TextureImporterCompression.Uncompressed, after.textureCompression,
                "the Default tab's compression");

            CollectionAssert.AreEqual(new Object[] { sprite }, V2Packables(v2Path));
        }

        [Test]
        public void An_upgraded_atlas_keeps_syncing()
        {
            var folder = MakeFolder("src_resync");
            var a = MakeSprite($"{folder}/a.png");
            var b = MakeSprite($"{folder}/b.png");
            SpriteAtlasSyncer.UpdateAtlas(
                SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("resync", folder), v2: false), new[] { a });
            SpriteAtlasSyncer.UpgradeAtlasesToV2(new[] { LoadSet("resync") });

            SpriteAtlasSyncer.UpdateAtlas(LoadSet("resync").Atlas, new[] { b });

            CollectionAssert.AreEqual(new Object[] { b }, V2Packables($"{TestRoot}/resync.spriteatlasv2"));
        }

        [Test]
        public void Upgrading_an_atlas_shared_by_two_sets_converts_it_once()
        {
            var shared = SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("shared", MakeFolder("src_shared")), v2: false);
            MakeSet("sharedtoo", MakeFolder("src_sharedtoo"));
            SetAtlasReference("sharedtoo", shared);

            var converted = SpriteAtlasSyncer.UpgradeAtlasesToV2(new[] { LoadSet("shared"), LoadSet("sharedtoo") });

            Assert.AreEqual(1, converted);
            var v2Path = $"{TestRoot}/shared.spriteatlasv2";
            Assert.AreEqual(v2Path, AssetDatabase.GetAssetPath(LoadSet("shared").Atlas));
            Assert.AreEqual(v2Path, AssetDatabase.GetAssetPath(LoadSet("sharedtoo").Atlas));
        }

        [Test]
        public void Upgrading_leaves_out_a_packable_whose_asset_is_gone()
        {
            var folder = MakeFolder("src_gone");
            var kept = MakeSprite($"{folder}/kept.png");
            var gone = MakeSprite($"{folder}/gone.png");
            SpriteAtlasSyncer.UpdateAtlas(
                SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("gone", folder), v2: false), new[] { kept, gone });
            AssetDatabase.SaveAssets();
            AssetDatabase.DeleteAsset($"{folder}/gone.png");

            SpriteAtlasSyncer.UpgradeAtlasesToV2(new[] { LoadSet("gone") });

            CollectionAssert.AreEqual(new Object[] { kept }, V2Packables($"{TestRoot}/gone.spriteatlasv2"));
        }

        [Test]
        public void Upgrading_says_which_atlas_lost_its_secondary_texture_settings()
        {
            // The one group of settings that is not carried over; it must not go unnoticed.
            var v1 = SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("secondary", MakeFolder("src_secondary")), v2: false);
            var so = new SerializedObject(v1);
            so.FindProperty("m_EditorData.secondaryTextureSettings").arraySize = 1;
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();

            LogAssert.Expect(LogType.Warning, new Regex("secondary\\.spriteatlasv2.*secondary texture settings"));
            var converted = SpriteAtlasSyncer.UpgradeAtlasesToV2(new[] { LoadSet("secondary") });

            Assert.AreEqual(1, converted);
        }

        [Test]
        public void Upgrading_leaves_a_variant_atlas_alone()
        {
            // A variant draws from its master atlas; Unity links the two differently in V2.
            var v1 = SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("variant", MakeFolder("src_variant")), v2: false);
            v1.SetIsVariant(true);
            EditorUtility.SetDirty(v1);
            AssetDatabase.SaveAssets();
            var v1Path = AssetDatabase.GetAssetPath(v1);

            LogAssert.Expect(LogType.Warning, new Regex("variant\\.spriteatlas.*variant atlas"));
            var converted = SpriteAtlasSyncer.UpgradeAtlasesToV2(new[] { LoadSet("variant") });

            Assert.AreEqual(0, converted);
            Assert.IsTrue(File.Exists(v1Path), "nothing was touched");
            Assert.AreEqual(v1Path, AssetDatabase.GetAssetPath(LoadSet("variant").Atlas));
        }

        [Test]
        public void Upgrading_leaves_a_v2_atlas_alone()
        {
            var atlas = SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("already", MakeFolder("src_already")), v2: true);

            Assert.AreEqual(0, SpriteAtlasSyncer.UpgradeAtlasesToV2(new[] { LoadSet("already") }));
            Assert.AreEqual(atlas, LoadSet("already").Atlas);
        }

        [Test]
        public void Upgrading_refuses_when_a_v2_file_of_that_name_is_already_there()
        {
            var v1Path = AssetDatabase.GetAssetPath(
                SpriteAtlasSyncer.EnsureAtlasAsset(MakeSet("taken", MakeFolder("src_taken")), v2: false));
            var other = new SpriteAtlasAsset();
            SpriteAtlasAsset.Save(other, $"{TestRoot}/taken.spriteatlasv2");
            Object.DestroyImmediate(other);
            AssetDatabase.ImportAsset($"{TestRoot}/taken.spriteatlasv2");

            LogAssert.Expect(LogType.Error, new Regex("taken\\.spriteatlasv2.*already exists"));
            var converted = SpriteAtlasSyncer.UpgradeAtlasesToV2(new[] { LoadSet("taken") });

            Assert.AreEqual(0, converted);
            Assert.IsTrue(File.Exists(v1Path), "nothing was touched");
            Assert.AreEqual(v1Path, AssetDatabase.GetAssetPath(LoadSet("taken").Atlas));
        }

        // ---- helpers ----

        private static string MakeFolder(string name)
        {
            AssetDatabase.CreateFolder(TestRoot, name);
            return $"{TestRoot}/{name}";
        }

        /// <summary>A saved SpriteSet named after its file, so its atlas lands at
        /// <c>TestRoot/&lt;setName&gt;.spriteatlas[v2]</c>.</summary>
        private static SpriteSet MakeSet(string setName, string folderAssetPath, params string[] alwaysInclude)
        {
            var s = ScriptableObject.CreateInstance<SpriteSet>();
            var so = new SerializedObject(s);
            so.FindProperty("setName").stringValue = setName;
            so.FindProperty("sourceFolder").objectReferenceValue =
                AssetDatabase.LoadAssetAtPath<DefaultAsset>(folderAssetPath);
            var include = so.FindProperty("alwaysInclude");
            include.arraySize = alwaysInclude.Length;
            for (var i = 0; i < alwaysInclude.Length; i++)
                include.GetArrayElementAtIndex(i).stringValue = alwaysInclude[i];
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.CreateAsset(s, $"{TestRoot}/{setName}.asset");
            return LoadSet(setName);
        }

        private static SpriteSet LoadSet(string setName) =>
            AssetDatabase.LoadAssetAtPath<SpriteSet>($"{TestRoot}/{setName}.asset");

        private static void SetAtlasReference(string setName, SpriteAtlas atlas)
        {
            var so = new SerializedObject(LoadSet(setName));
            so.FindProperty("atlas").objectReferenceValue = atlas;
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
        }

        private static List<string> Keys(SpriteSet set)
        {
            var keys = new List<string>();
            foreach (var (key, _) in set.Entries) keys.Add(key);
            return keys;
        }

        private static Sprite MakeSprite(string pngPath, FilterMode filter = FilterMode.Bilinear)
        {
            var t = new Texture2D(4, 4);
            var bytes = t.EncodeToPNG();
            Object.DestroyImmediate(t);
            File.WriteAllBytes(pngPath, bytes);
            AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceUpdate);
            var importer = (TextureImporter)AssetImporter.GetAtPath(pngPath);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.filterMode = filter;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Sprite>(pngPath);
        }

        /// <summary>The input list of a V2 atlas, read from its file — the imported
        /// <see cref="SpriteAtlas"/> only shows what was packed.</summary>
        private static List<Object> V2Packables(string v2Path)
        {
            var asset = SpriteAtlasAsset.Load(v2Path);
            Assert.IsNotNull(asset, $"no V2 atlas at {v2Path}");
            var prop = new SerializedObject(asset).FindProperty("m_ImporterData.packables");
            Assert.IsNotNull(prop, "V2 packables property path changed; test fixture stale");
            var list = new List<Object>();
            for (var i = 0; i < prop.arraySize; i++)
                list.Add(prop.GetArrayElementAtIndex(i).objectReferenceValue);
            return list;
        }

        /// <summary>The warnings logged while <paramref name="act"/> runs: an unexpected warning
        /// does not fail a test by itself, so its absence has to be looked for.</summary>
        private static List<string> WarningsDuring(System.Action act)
        {
            var warnings = new List<string>();
            void OnLog(string condition, string stackTrace, LogType type)
            {
                if (type == LogType.Warning) warnings.Add(condition);
            }
            UnityEngine.Application.logMessageReceived += OnLog;
            try { act(); }
            finally { UnityEngine.Application.logMessageReceived -= OnLog; }
            return warnings;
        }
    }
}
