using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Editor;
using UnityEditor;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.TestTools;

namespace PromptUGUI.Tests.Editor
{
    public class SpriteAtlasSyncerTests
    {
        private const string TestRoot = "Assets/__test_iconsync__";
        private readonly List<string> _toCleanup = new();

        [SetUp]
        public void Setup()
        {
            if (!AssetDatabase.IsValidFolder(TestRoot))
                AssetDatabase.CreateFolder("Assets", "__test_iconsync__");
        }

        // KNOWN FLAKE (environmental, not a real failure): the AssetDatabase.DeleteAsset calls
        // below run the project's AssetPostprocessors, including the IDE integration's project-file
        // sync (e.g. Rider's CodeEditorProjectSync). When the IDE has Assembly-CSharp.csproj open,
        // that sync can throw "IOException: Sharing violation on ...csproj", which Unity's test
        // runner reports as an unhandled log message and fails whichever test is in teardown
        // (often Scan_follows_template_param_full_placeholder). It is unrelated to PromptUGUI —
        // re-run, or close the IDE while running these tests.
        [TearDown]
        public void Teardown()
        {
            foreach (var p in _toCleanup) AssetDatabase.DeleteAsset(p);
            _toCleanup.Clear();
            AssetDatabase.DeleteAsset(TestRoot);
        }

        [Test]
        public void Scan_finds_icon_refs_in_ui_xml()
        {
            var path = $"{TestRoot}/sample.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Screen name='S'>
                      <Icon name='ui:settings'/>
                      <Icon name='art:gold-coin'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("ui", "settings")));
            Assert.That(refs, Does.Contain(("art", "gold-coin")));
        }

        [Test]
        public void Scan_skips_dynamic_icon_outside_template()
        {
            var path = $"{TestRoot}/dyn.ui.xml";
            // Unique 'testdyn' namespace so the assertion can't be tripped by real
            // 'ui:*' refs in host-project .ui.xml files (the scan walks the whole project).
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Screen name='S'>
                      <Icon name='testdyn:{{kind}}'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            // Parser now accepts '{{...}}' (Template substitution placeholder).
            // Outside a <Template>, no Param flow exists; syncer skips with a warning
            // — caller must list candidates in SpriteSet.alwaysInclude.
            LogAssert.ignoreFailingMessages = true;
            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            LogAssert.ignoreFailingMessages = false;
            foreach (var (ns, _) in refs) Assert.AreNotEqual("testdyn", ns);
        }

        [Test]
        public void Scan_picks_up_variant_overrides()
        {
            var path = $"{TestRoot}/variant.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Screen name='S'>
                      <Icon name='ui:sun' name.dark='ui:moon'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("ui", "sun")));
            Assert.That(refs, Does.Contain(("ui", "moon")));
        }

        [Test]
        public void Scan_warns_on_PromptUGUI_doc_with_misnamed_xml_extension()
        {
            // A common foot-gun: Template library file is named ".xml" instead of
            // ".ui.xml". Scanner filters on .ui.xml so the file is silently skipped
            // and any <Icon name="{{x}}"/> Param flow it would have contributed is
            // missing — Template invocations in other files then look unanalyzable.
            // Detect on file-content sniff (XmlReader root element) and warn so the
            // user can rename to .ui.xml.
            var path = $"{TestRoot}/MisnamedTemplate.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Template name='TestSyncerMisnamed'>
                      <Param name='icon'/>
                      <Icon name='{{icon}}'/>
                    </Template>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            LogAssert.Expect(LogType.Warning,
                new System.Text.RegularExpressions.Regex("MisnamedTemplate\\.xml.*\\.ui\\.xml"));
            SpriteAtlasSyncer.ScanXmlReferences();
        }

        [Test]
        public void Scan_does_not_warn_on_non_PromptUGUI_xml_files()
        {
            // Other .xml files in the project (Unity .meta-adjacent configs, manifests,
            // user data, etc.) must not trigger the misnamed-extension warning — the
            // detector sniffs the root element, not just the filename.
            var path = $"{TestRoot}/UnrelatedConfig.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><SomeOtherSchema>
                    <value>not a PromptUGUI document</value>
                  </SomeOtherSchema>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            // LogAssert.NoUnexpectedReceived at TearDown enforces no stray warning.
            SpriteAtlasSyncer.ScanXmlReferences();
        }

        [Test]
        public void Scan_follows_template_param_full_placeholder()
        {
            // <Icon name="{{iconName}}"/> — invocation arg is the full set:icon string.
            // Use TestSyncer_* prefixes so assertions aren't contaminated by real
            // .ui.xml files in the host project (the scan walks the whole project).
            var path = $"{TestRoot}/tpl_full.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Template name='TestSyncerIconBtn'>
                      <Param name='iconName'/>
                      <Icon name='{{iconName}}'/>
                    </Template>
                    <Screen name='S'>
                      <TestSyncerIconBtn iconName='testset:TestSyncer_Foo'/>
                      <TestSyncerIconBtn iconName='testset:TestSyncer_Bar'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("testset", "TestSyncer_Foo")));
            Assert.That(refs, Does.Contain(("testset", "TestSyncer_Bar")));
        }

        [Test]
        public void Scan_follows_template_param_partial_placeholder()
        {
            // <Icon name="solar:{{x}}"/> — invocation arg is the icon-name half.
            // Don't use Param name 'id' — that's a reserved attribute consumed by
            // the parser into ElementNode.Id, not ElementNode.Attributes.
            var path = $"{TestRoot}/tpl_partial.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Template name='TestSyncerSolar'>
                      <Param name='which'/>
                      <Icon name='testset:{{which}}'/>
                    </Template>
                    <Screen name='S'>
                      <TestSyncerSolar which='TestSyncer_Knife'/>
                      <TestSyncerSolar which='TestSyncer_Spoon'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("testset", "TestSyncer_Knife")));
            Assert.That(refs, Does.Contain(("testset", "TestSyncer_Spoon")));
        }

        [Test]
        public void Scan_follows_template_variant_param_placeholder()
        {
            // Param can drive a variant override (name.dark="{{x}}").
            var path = $"{TestRoot}/tpl_variant.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Template name='TestSyncerThemeIcon'>
                      <Param name='dark'/>
                      <Icon name='testset:TestSyncer_Sun' name.dark='{{dark}}'/>
                    </Template>
                    <Screen name='S'>
                      <TestSyncerThemeIcon dark='testset:TestSyncer_Moon'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("testset", "TestSyncer_Sun")));
            Assert.That(refs, Does.Contain(("testset", "TestSyncer_Moon")));
        }

        [Test]
        public void Scan_uses_template_param_default_when_invocation_omits_arg()
        {
            // Param has default; invocation may omit the arg. Treat default as the
            // effective value so default-only templates still pack the right icon.
            var path = $"{TestRoot}/tpl_default.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Template name='TestSyncerCoin'>
                      <Param name='kind' default='TestSyncer_Gold'/>
                      <Icon name='testset:{{kind}}'/>
                    </Template>
                    <Screen name='S'>
                      <TestSyncerCoin/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("testset", "TestSyncer_Gold")));
        }

        [Test]
        public void Scan_warns_on_forwarded_template_arg()
        {
            // Outer Template forwards its own Param into inner Template's Param —
            // syncer can't statically resolve the chain; warn and skip.
            var path = $"{TestRoot}/tpl_forward.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Template name='TestSyncerInner'>
                      <Param name='i'/>
                      <Icon name='{{i}}'/>
                    </Template>
                    <Template name='TestSyncerOuter'>
                      <Param name='passthrough'/>
                      <TestSyncerInner i='{{passthrough}}'/>
                    </Template>
                    <Screen name='S'>
                      <TestSyncerOuter passthrough='testset:TestSyncer_Forwarded'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            LogAssert.ignoreFailingMessages = true;
            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            LogAssert.ignoreFailingMessages = false;
            // Forwarded form is unanalyzable — must NOT silently include.
            Assert.IsFalse(refs.Contains(("testset", "TestSyncer_Forwarded")));
        }

        [Test]
        public void Scan_warns_on_complex_substitution_in_template_body()
        {
            // Multi-placeholder body shapes (e.g. "solar:{{a}}-{{b}}") aren't
            // covered by the simple full/partial recognizer — warn, no flow.
            var path = $"{TestRoot}/tpl_complex.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Template name='TestSyncerCombo'>
                      <Param name='a'/>
                      <Param name='b'/>
                      <Icon name='testset:{{a}}-{{b}}'/>
                    </Template>
                    <Screen name='S'>
                      <TestSyncerCombo a='TestSyncer_X' b='TestSyncer_Y'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            LogAssert.ignoreFailingMessages = true;
            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            LogAssert.ignoreFailingMessages = false;
            Assert.IsFalse(refs.Contains(("testset", "TestSyncer_X-TestSyncer_Y")));
        }

        [Test]
        public void EnumerateSpriteSources_returns_pathkey_for_root_file()
        {
            var folder = $"{TestRoot}/icons";
            AssetDatabase.CreateFolder(TestRoot, "icons");
            var pngPath = $"{folder}/foo.png";
            File.WriteAllBytes(pngPath, MakeBlankPng());
            AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(pngPath) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.SaveAndReimport();
            }

            var entries = SpriteAtlasSyncer.EnumerateSpriteSources(folder);
            var keys = new List<string>();
            foreach (var (k, _) in entries) keys.Add(k);
            Assert.That(keys, Does.Contain("foo"),
                $"Expected 'foo' in entries; keys: {string.Join(", ", keys)}");
        }

        [Test]
        public void EnumerateSpriteSources_returns_pathkey_with_subfolder()
        {
            // File at <folder>/UI/heart.png should produce key "UI/heart" (relative
            // path under sourceFolder, '/' separator, no extension).
            var folder = $"{TestRoot}/icons_sub";
            AssetDatabase.CreateFolder(TestRoot, "icons_sub");
            AssetDatabase.CreateFolder(folder, "UI");
            var pngPath = $"{folder}/UI/heart.png";
            File.WriteAllBytes(pngPath, MakeBlankPng());
            ImportAsSprite(pngPath);

            var entries = SpriteAtlasSyncer.EnumerateSpriteSources(folder);
            var keys = new List<string>();
            foreach (var (k, _) in entries) keys.Add(k);
            Assert.That(keys, Does.Contain("UI/heart"),
                $"Expected 'UI/heart' in entries; keys: {string.Join(", ", keys)}");
        }

        [Test]
        public void EnumerateSpriteSources_returns_both_entries_on_basename_collision()
        {
            // Two PNGs sharing a basename in different subfolders must each appear
            // with their own pathKey — no first-wins, no warning.
            var folder = $"{TestRoot}/icons_dup";
            AssetDatabase.CreateFolder(TestRoot, "icons_dup");
            AssetDatabase.CreateFolder(folder, "UI");
            AssetDatabase.CreateFolder(folder, "Combat");
            var pngA = $"{folder}/UI/heart.png";
            var pngB = $"{folder}/Combat/heart.png";
            File.WriteAllBytes(pngA, MakeBlankPng());
            File.WriteAllBytes(pngB, MakeBlankPng());
            ImportAsSprite(pngA);
            ImportAsSprite(pngB);

            var entries = SpriteAtlasSyncer.EnumerateSpriteSources(folder);
            var keys = new HashSet<string>();
            foreach (var (k, _) in entries) keys.Add(k);
            Assert.That(keys, Does.Contain("UI/heart"));
            Assert.That(keys, Does.Contain("Combat/heart"));
        }

        [Test]
        public void EnumerateSpriteSources_forces_sprite_single_on_default_texture()
        {
            var folder = $"{TestRoot}/icons_default";
            AssetDatabase.CreateFolder(TestRoot, "icons_default");
            var pngPath = $"{folder}/baz.png";
            File.WriteAllBytes(pngPath, MakeBlankPng());
            AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            Assert.IsNotNull(importer);
            importer.textureType = TextureImporterType.Default;
            importer.SaveAndReimport();

            SpriteAtlasSyncer.EnumerateSpriteSources(folder);

            var after = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            Assert.AreEqual(TextureImporterType.Sprite, after.textureType);
            Assert.AreEqual(SpriteImportMode.Single, after.spriteImportMode);
        }

        [Test]
        public void EnumerateSpriteSources_sets_uncompressed_on_default_texture()
        {
            // Repro for SpriteAtlas pack-time warning: "Source Texture (...) is using
            // compressed format. To ensure no loss in source pixel details when
            // packing to SpriteAtlas, please use uncompressed format in TextureImporter."
            // Default TextureImporter.textureCompression is Compressed; the syncer's
            // one-time Sprite conversion must also flip compression to Uncompressed.
            // (Existing Sprite importers are intentionally left alone — author choice.)
            var folder = $"{TestRoot}/icons_compress_default";
            AssetDatabase.CreateFolder(TestRoot, "icons_compress_default");
            var pngPath = $"{folder}/raw.png";
            File.WriteAllBytes(pngPath, MakeBlankPng());
            AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            Assert.IsNotNull(importer);
            importer.textureType = TextureImporterType.Default;
            importer.SaveAndReimport();

            SpriteAtlasSyncer.EnumerateSpriteSources(folder);

            var after = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            Assert.AreEqual(TextureImporterCompression.Uncompressed, after.textureCompression,
                "Fresh PNG conversion to Sprite must set Uncompressed to avoid atlas warning.");
        }

        [Test]
        public void ResetTextureImportSettings_forces_canonical_format()
        {
            // Inspector "Reset All Textures Format" button entry point. Unlike the
            // implicit-on-sync flow (which respects author tweaks on already-Sprite
            // imports), this is an explicit user-triggered force: every texture in the
            // folder ends up Sprite + Single + Uncompressed, overriding prior config.
            var folder = $"{TestRoot}/icons_reset";
            AssetDatabase.CreateFolder(TestRoot, "icons_reset");
            var pngPath = $"{folder}/r.png";
            File.WriteAllBytes(pngPath, MakeBlankPng());
            AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            Assert.IsNotNull(importer);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Multiple;
            importer.textureCompression = TextureImporterCompression.Compressed;
            importer.SaveAndReimport();

            var n = SpriteAtlasSyncer.ResetTextureImportSettings(folder);

            Assert.AreEqual(1, n);
            var after = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            Assert.AreEqual(TextureImporterType.Sprite, after.textureType);
            Assert.AreEqual(SpriteImportMode.Single, after.spriteImportMode);
            Assert.AreEqual(TextureImporterCompression.Uncompressed, after.textureCompression);
        }

        [Test]
        public void ResetTextureImportSettings_walks_subfolders()
        {
            // Mirrors EnumerateSpriteSources: recursive over subfolders.
            var folder = $"{TestRoot}/icons_reset_sub";
            AssetDatabase.CreateFolder(TestRoot, "icons_reset_sub");
            AssetDatabase.CreateFolder(folder, "Sub");
            var rootPng = $"{folder}/root.png";
            var subPng = $"{folder}/Sub/leaf.png";
            File.WriteAllBytes(rootPng, MakeBlankPng());
            File.WriteAllBytes(subPng, MakeBlankPng());
            AssetDatabase.ImportAsset(rootPng, ImportAssetOptions.ForceUpdate);
            AssetDatabase.ImportAsset(subPng, ImportAssetOptions.ForceUpdate);

            var n = SpriteAtlasSyncer.ResetTextureImportSettings(folder);

            Assert.AreEqual(2, n);
        }

        [Test]
        public void ApplyImportSettingsToFolder_propagates_template_settings_to_others()
        {
            // Inspector "Apply to All Textures" entry point: copy a chosen template texture's
            // TextureImporter onto every other texture in the folder, preserving whatever
            // settings the user dialed in via the embedded importer inspector.
            var folder = $"{TestRoot}/icons_apply";
            AssetDatabase.CreateFolder(TestRoot, "icons_apply");
            var templatePng = $"{folder}/template.png";
            var otherPng = $"{folder}/other.png";
            File.WriteAllBytes(templatePng, MakeBlankPng());
            File.WriteAllBytes(otherPng, MakeBlankPng());
            AssetDatabase.ImportAsset(templatePng, ImportAssetOptions.ForceUpdate);
            AssetDatabase.ImportAsset(otherPng, ImportAssetOptions.ForceUpdate);

            var t = AssetImporter.GetAtPath(templatePng) as TextureImporter;
            Assert.IsNotNull(t);
            t.textureType = TextureImporterType.Sprite;
            t.spriteImportMode = SpriteImportMode.Single;
            t.textureCompression = TextureImporterCompression.Compressed;
            t.filterMode = FilterMode.Point;
            t.SaveAndReimport();

            var beforeOther = AssetImporter.GetAtPath(otherPng) as TextureImporter;
            Assert.IsNotNull(beforeOther);
            beforeOther.filterMode = FilterMode.Bilinear;
            beforeOther.textureCompression = TextureImporterCompression.Uncompressed;
            beforeOther.SaveAndReimport();

            var n = SpriteAtlasSyncer.ApplyImportSettingsToFolder(templatePng, folder);

            Assert.AreEqual(1, n, "Should have updated 1 PNG (excluding the template).");
            var after = AssetImporter.GetAtPath(otherPng) as TextureImporter;
            Assert.AreEqual(FilterMode.Point, after.filterMode);
            Assert.AreEqual(TextureImporterCompression.Compressed, after.textureCompression);
            Assert.AreEqual(TextureImporterType.Sprite, after.textureType);
        }

        [Test]
        public void ApplyImportSettingsToFolder_walks_subfolders()
        {
            var folder = $"{TestRoot}/icons_apply_sub";
            AssetDatabase.CreateFolder(TestRoot, "icons_apply_sub");
            AssetDatabase.CreateFolder(folder, "Sub");
            var template = $"{folder}/tpl.png";
            var leaf = $"{folder}/Sub/leaf.png";
            File.WriteAllBytes(template, MakeBlankPng());
            File.WriteAllBytes(leaf, MakeBlankPng());
            AssetDatabase.ImportAsset(template, ImportAssetOptions.ForceUpdate);
            AssetDatabase.ImportAsset(leaf, ImportAssetOptions.ForceUpdate);
            var t = AssetImporter.GetAtPath(template) as TextureImporter;
            Assert.IsNotNull(t);
            t.textureType = TextureImporterType.Sprite;
            t.filterMode = FilterMode.Point;
            t.SaveAndReimport();

            var n = SpriteAtlasSyncer.ApplyImportSettingsToFolder(template, folder);

            Assert.AreEqual(1, n);
            var after = AssetImporter.GetAtPath(leaf) as TextureImporter;
            Assert.AreEqual(FilterMode.Point, after.filterMode);
        }

        [Test]
        public void ApplyImportSettingsToFolder_skips_template_itself()
        {
            var folder = $"{TestRoot}/icons_apply_skip";
            AssetDatabase.CreateFolder(TestRoot, "icons_apply_skip");
            var only = $"{folder}/sole.png";
            File.WriteAllBytes(only, MakeBlankPng());
            AssetDatabase.ImportAsset(only, ImportAssetOptions.ForceUpdate);
            var t = AssetImporter.GetAtPath(only) as TextureImporter;
            Assert.IsNotNull(t);
            t.textureType = TextureImporterType.Sprite;
            t.SaveAndReimport();

            var n = SpriteAtlasSyncer.ApplyImportSettingsToFolder(only, folder);

            Assert.AreEqual(0, n, "Template itself must not be counted.");
        }

        [Test]
        public void FindFirstTexture_returns_alphabetically_first_under_folder()
        {
            var folder = $"{TestRoot}/icons_first";
            AssetDatabase.CreateFolder(TestRoot, "icons_first");
            var b = $"{folder}/b.png";
            var a = $"{folder}/a.png";
            File.WriteAllBytes(b, MakeBlankPng());
            File.WriteAllBytes(a, MakeBlankPng());
            AssetDatabase.ImportAsset(b, ImportAssetOptions.ForceUpdate);
            AssetDatabase.ImportAsset(a, ImportAssetOptions.ForceUpdate);

            var first = SpriteAtlasSyncer.FindFirstTexture(folder);

            Assert.AreEqual(a, first);
        }

        [Test]
        public void FindFirstTexture_returns_null_for_empty_folder()
        {
            var folder = $"{TestRoot}/icons_empty";
            AssetDatabase.CreateFolder(TestRoot, "icons_empty");

            Assert.IsNull(SpriteAtlasSyncer.FindFirstTexture(folder));
        }

        // The four EnsureAtlasAsset tests below read and write the settings through the V1
        // SpriteAtlas object, so they name that format instead of following the host project's
        // Sprite Packer mode. Their V2 twins are in SpriteAtlasFormatTests.

        [Test]
        public void EnsureAtlasAsset_inherits_filter_mode_from_first_texture()
        {
            // Newly-created atlases should pick up FilterMode from the alphabetically
            // first texture in the source folder, so atlas filtering matches the icons it
            // packs (pixel-art games typically want Point on both).
            var folder = MakeFolder("icons_atlas_filter");
            var pngPath = $"{folder}/a.png";
            File.WriteAllBytes(pngPath, MakeBlankPng());
            AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceUpdate);
            var ti = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            Assert.IsNotNull(ti);
            ti.textureType = TextureImporterType.Sprite;
            ti.filterMode = FilterMode.Point;
            ti.SaveAndReimport();

            var set = MakeIconSetAssetWithFolder("ifset", "ifset", folder);
            _toCleanup.Add($"{TestRoot}/ifset.spriteatlas");

            var atlas = SpriteAtlasSyncer.EnsureAtlasAsset(set, v2: false);

            Assert.IsNotNull(atlas);
            var ts = atlas.GetTextureSettings();
            Assert.AreEqual(FilterMode.Point, ts.filterMode);
        }

        [Test]
        public void EnsureAtlasAsset_packs_without_rotation_or_tight_packing()
        {
            // blur / glow clamp their samples to the sprite's own rectangle, which is only THIS
            // sprite while neither switch is on: rotation turns the uv axes against the sprite's
            // (uGUI already draws such entries wrong), and tight packing lets a neighbour sit inside
            // this sprite's transparent corners — invisible until something blurs the alpha.
            // spec 2026-09-02 §4.5.
            var folder = MakeFolder("icons_atlas_packing");
            var set = MakeIconSetAssetWithFolder("pkset", "pkset", folder);
            _toCleanup.Add($"{TestRoot}/pkset.spriteatlas");

            var atlas = SpriteAtlasSyncer.EnsureAtlasAsset(set, v2: false);

            Assert.IsNotNull(atlas);
            var ps = atlas.GetPackingSettings();
            Assert.IsFalse(ps.enableRotation, "enableRotation");
            Assert.IsFalse(ps.enableTightPacking, "enableTightPacking");
        }

        [Test]
        public void An_existing_atlas_with_unsafe_packing_is_reported_not_rewritten()
        {
            // Changing an existing atlas's packing needs a Pack Preview to take effect and would
            // silently reshuffle every sprite, so the syncer says so and leaves it to the author.
            var folder = MakeFolder("icons_atlas_unsafe");
            var set = MakeIconSetAssetWithFolder("unsafeset", "unsafeset", folder);
            _toCleanup.Add($"{TestRoot}/unsafeset.spriteatlas");
            var atlas = SpriteAtlasSyncer.EnsureAtlasAsset(set, v2: false);
            var ps = atlas.GetPackingSettings();
            ps.enableRotation = true;
            atlas.SetPackingSettings(ps);

            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("enableRotation"));
            SpriteAtlasSyncer.WarnIfPackingUnsafe(set.SetName, atlas);

            Assert.IsTrue(atlas.GetPackingSettings().enableRotation,
                "the setting is the author's to change — Pack Preview has to follow it");
        }

        [Test]
        public void EnsureAtlasAsset_keeps_default_filter_mode_when_folder_empty()
        {
            // No PNGs to derive FilterMode from → leave the atlas's default untouched
            // rather than guessing.
            var folder = MakeFolder("icons_atlas_empty");
            var set = MakeIconSetAssetWithFolder("efset", "efset", folder);
            _toCleanup.Add($"{TestRoot}/efset.spriteatlas");

            var atlas = SpriteAtlasSyncer.EnsureAtlasAsset(set, v2: false);

            Assert.IsNotNull(atlas);
            // Default SpriteAtlas TextureSettings.filterMode is Bilinear.
            Assert.AreEqual(FilterMode.Bilinear, atlas.GetTextureSettings().filterMode);
        }

        [Test]
        public void EnumerateSpriteSources_leaves_existing_sprite_importer_untouched()
        {
            var folder = $"{TestRoot}/icons_multi";
            AssetDatabase.CreateFolder(TestRoot, "icons_multi");
            var pngPath = $"{folder}/sheet.png";
            File.WriteAllBytes(pngPath, MakeBlankPng());
            AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            Assert.IsNotNull(importer);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Multiple;
            importer.SaveAndReimport();

            SpriteAtlasSyncer.EnumerateSpriteSources(folder);

            var after = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            Assert.AreEqual(TextureImporterType.Sprite, after.textureType);
            Assert.AreEqual(SpriteImportMode.Multiple, after.spriteImportMode,
                "Author-configured Multiple sheet must not be silently flipped to Single");
        }

        [Test]
        public void EnumerateSpriteSources_picks_up_jpg_alongside_png()
        {
            // Multi-format coverage: glob-based *.png enumeration would miss JPG.
            // After switching to AssetDatabase.FindAssets("t:Texture2D" ∪ "t:Sprite"),
            // any importer-recognized image file in the folder is included.
            var folder = $"{TestRoot}/icons_mixed";
            AssetDatabase.CreateFolder(TestRoot, "icons_mixed");
            var pngPath = $"{folder}/p.png";
            var jpgPath = $"{folder}/j.jpg";
            File.WriteAllBytes(pngPath, MakeBlankPng());
            File.WriteAllBytes(jpgPath, MakeBlankJpg());
            ImportAsSprite(pngPath);
            ImportAsSprite(jpgPath);

            var entries = SpriteAtlasSyncer.EnumerateSpriteSources(folder);
            var keys = new HashSet<string>();
            foreach (var (k, _) in entries) keys.Add(k);
            Assert.That(keys, Does.Contain("p"));
            Assert.That(keys, Does.Contain("j"));
        }

        [Test]
        public void EnumerateSpriteSources_returns_entries_in_stable_path_order()
        {
            var folder = $"{TestRoot}/icons_order";
            AssetDatabase.CreateFolder(TestRoot, "icons_order");
            var c = $"{folder}/c.png";
            var a = $"{folder}/a.png";
            var b = $"{folder}/b.png";
            File.WriteAllBytes(c, MakeBlankPng()); ImportAsSprite(c);
            File.WriteAllBytes(a, MakeBlankPng()); ImportAsSprite(a);
            File.WriteAllBytes(b, MakeBlankPng()); ImportAsSprite(b);

            var entries = SpriteAtlasSyncer.EnumerateSpriteSources(folder);
            var keys = new List<string>();
            foreach (var (k, _) in entries) keys.Add(k);
            Assert.AreEqual(new[] { "a", "b", "c" }, keys.ToArray());
        }

        [Test]
        public void UpdateAtlas_v2_does_not_accumulate_packables_on_repeated_sync()
        {
            var folder = $"{TestRoot}/v2";
            AssetDatabase.CreateFolder(TestRoot, "v2");

            // Bootstrap a V2 atlas asset on disk via AssetDatabase.CreateAsset.
            // Unity logs an error about CreateAsset for .spriteatlasv2 but it does
            // produce a usable file; LogAssert.Expect absorbs that diagnostic.
            var atlasPath = $"{folder}/test.spriteatlasv2";
            LogAssert.Expect(LogType.Error,
                new System.Text.RegularExpressions.Regex("CreateAsset.*spriteatlasv2"));
            var v2 = new SpriteAtlasAsset();
            AssetDatabase.CreateAsset(v2, atlasPath);
            AssetDatabase.SaveAssets();
            _toCleanup.Add(atlasPath);

            // Two distinct sprite assets so we can verify the second sync replaces, not appends.
            var pngA = $"{folder}/a.png";
            File.WriteAllBytes(pngA, MakeBlankPng());
            ImportAsSprite(pngA);
            _toCleanup.Add(pngA);
            var spriteA = AssetDatabase.LoadAssetAtPath<Sprite>(pngA);

            var pngB = $"{folder}/b.png";
            File.WriteAllBytes(pngB, MakeBlankPng());
            ImportAsSprite(pngB);
            _toCleanup.Add(pngB);
            var spriteB = AssetDatabase.LoadAssetAtPath<Sprite>(pngB);

            var atlas = AssetDatabase.LoadAssetAtPath<UnityEngine.U2D.SpriteAtlas>(atlasPath);
            Assume.That(atlas, Is.Not.Null, "V2 atlas bootstrap failed; cannot run test");

            SpriteAtlasSyncer.UpdateAtlas(atlas, new[] { spriteA });
            SpriteAtlasSyncer.UpdateAtlas(atlas, new[] { spriteB });
            AssetDatabase.SaveAssets();

            // Read packables directly from the V2 asset's serialized data — master's
            // runtime view doesn't reflect the V2 input list.
            var reloaded = SpriteAtlasAsset.Load(atlasPath);
            var so = new SerializedObject(reloaded);
            var prop = so.FindProperty("m_ImporterData.packables");
            Assert.IsNotNull(prop, "V2 packables property path changed; test fixture stale");
            Assert.AreEqual(1, prop.arraySize,
                $"V2 atlas should have exactly 1 packable after two syncs, got {prop.arraySize}");
        }

        private void ImportAsSprite(string pngPath)
        {
            AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.SaveAndReimport();
        }

        [Test]
        public void SyncAll_aborts_on_duplicate_setname()
        {
            var a = MakeIconSetAsset("a", "ui");
            var b = MakeIconSetAsset("b", "ui");
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("duplicate SpriteSet"));
            SpriteAtlasSyncer.SyncAll(new[] { a, b });
        }

        [Test]
        public void SyncAll_persists_pathkey_entries_for_subfolder_files()
        {
            // XML uses 'ui:UI/heart' → SpriteSet.entries should contain key "UI/heart".
            var folder = MakeFolder("sub_a");
            AssetDatabase.CreateFolder(folder, "UI");
            var pngPath = $"{folder}/UI/heart.png";
            File.WriteAllBytes(pngPath, MakeBlankPng());
            ImportAsSprite(pngPath);

            WriteXml("a.ui.xml", "<Icon name='ui:UI/heart'/>");
            var set = MakeIconSetAssetWithFolder("setA", "ui", folder);

            SpriteAtlasSyncer.SyncAll(new[] { set });

            var keys = new List<string>();
            foreach (var (k, _) in set.Entries) keys.Add(k);
            Assert.That(keys, Does.Contain("UI/heart"),
                $"Expected 'UI/heart' in entries; got: {string.Join(", ", keys)}");
        }

        [Test]
        public void SyncAll_persists_bare_alias_when_unique()
        {
            // Single 'UI/heart.png' (no collision) → both 'UI/heart' and 'heart' should
            // be in entries, so XML can reference either form.
            var folder = MakeFolder("sub_b");
            AssetDatabase.CreateFolder(folder, "UI");
            var pngPath = $"{folder}/UI/heart.png";
            File.WriteAllBytes(pngPath, MakeBlankPng());
            ImportAsSprite(pngPath);

            WriteXml("b.ui.xml", "<Icon name='ui:UI/heart'/>");
            var set = MakeIconSetAssetWithFolder("setB", "ui", folder);

            SpriteAtlasSyncer.SyncAll(new[] { set });

            var keys = new HashSet<string>();
            foreach (var (k, _) in set.Entries) keys.Add(k);
            Assert.That(keys, Does.Contain("UI/heart"));
            Assert.That(keys, Does.Contain("heart"),
                $"Bare alias 'heart' missing; got: {string.Join(", ", keys)}");
        }

        [Test]
        public void SyncAll_no_bare_alias_on_collision()
        {
            // Two heart.png files in different subfolders; XML references both via path
            // form. SpriteSet.entries should contain both pathKeys but NO bare 'heart'.
            var folder = MakeFolder("sub_c");
            AssetDatabase.CreateFolder(folder, "UI");
            AssetDatabase.CreateFolder(folder, "Combat");
            var pngA = $"{folder}/UI/heart.png";
            var pngB = $"{folder}/Combat/heart.png";
            File.WriteAllBytes(pngA, MakeBlankPng());
            File.WriteAllBytes(pngB, MakeBlankPng());
            ImportAsSprite(pngA);
            ImportAsSprite(pngB);

            WriteXml("c.ui.xml",
                "<Icon name='ui:UI/heart'/><Icon name='ui:Combat/heart'/>");
            var set = MakeIconSetAssetWithFolder("setC", "ui", folder);

            SpriteAtlasSyncer.SyncAll(new[] { set });

            var keys = new HashSet<string>();
            foreach (var (k, _) in set.Entries) keys.Add(k);
            Assert.That(keys, Does.Contain("UI/heart"));
            Assert.That(keys, Does.Contain("Combat/heart"));
            Assert.That(keys, Does.Not.Contain("heart"),
                $"Bare 'heart' must NOT alias when ambiguous; got: {string.Join(", ", keys)}");
        }

        [Test]
        public void SyncAll_errors_on_ambiguous_bare_reference()
        {
            // Two heart.png files; XML uses bare 'ui:heart' → must error and list candidates.
            var folder = MakeFolder("sub_d");
            AssetDatabase.CreateFolder(folder, "UI");
            AssetDatabase.CreateFolder(folder, "Combat");
            File.WriteAllBytes($"{folder}/UI/heart.png", MakeBlankPng());
            File.WriteAllBytes($"{folder}/Combat/heart.png", MakeBlankPng());
            ImportAsSprite($"{folder}/UI/heart.png");
            ImportAsSprite($"{folder}/Combat/heart.png");

            WriteXml("d.ui.xml", "<Icon name='ui:heart'/>");
            var set = MakeIconSetAssetWithFolder("setD", "ui", folder);

            LogAssert.Expect(LogType.Error,
                new System.Text.RegularExpressions.Regex(
                    "ambiguous.*UI/heart.*Combat/heart|ambiguous.*Combat/heart.*UI/heart"));
            SpriteAtlasSyncer.SyncAll(new[] { set });
        }

        // ---- helpers ----

        private SpriteSet MakeIconSetAsset(string fileName, string setName)
        {
            var s = ScriptableObject.CreateInstance<SpriteSet>();
            var so = new SerializedObject(s);
            so.FindProperty("setName").stringValue = setName;
            so.ApplyModifiedProperties();
            var path = $"{TestRoot}/{fileName}.asset";
            AssetDatabase.CreateAsset(s, path);
            _toCleanup.Add(path);
            return AssetDatabase.LoadAssetAtPath<SpriteSet>(path);
        }

        private SpriteSet MakeIconSetAssetWithFolder(string fileName, string setName,
            string folderAssetPath)
        {
            var s = ScriptableObject.CreateInstance<SpriteSet>();
            var so = new SerializedObject(s);
            so.FindProperty("setName").stringValue = setName;
            so.FindProperty("sourceFolder").objectReferenceValue =
                AssetDatabase.LoadAssetAtPath<DefaultAsset>(folderAssetPath);
            so.ApplyModifiedProperties();
            var path = $"{TestRoot}/{fileName}.asset";
            AssetDatabase.CreateAsset(s, path);
            _toCleanup.Add(path);
            return AssetDatabase.LoadAssetAtPath<SpriteSet>(path);
        }

        [Test]
        public void Scan_picks_up_Image_sprite_colon_form()
        {
            var path = $"{TestRoot}/image_sprite.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Screen name='S_image_sprite'>
                      <Image sprite='ui:dialog'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("ui", "dialog")));
        }

        [Test]
        public void Scan_picks_up_six_other_controls_sprite_colon_form()
        {
            var path = $"{TestRoot}/six_controls.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Screen name='S_six_controls'>
                      <Btn sprite='ui:btn-bg'/>
                      <Toggle sprite='ui:check'/>
                      <Slider sprite='ui:slider-bg'/>
                      <Dropdown sprite='ui:dropdown-bg'/>
                      <ScrollList sprite='ui:scroll-bg' itemTemplate='Frame'/>
                      <InputField sprite='ui:input-bg'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("ui", "btn-bg")));
            Assert.That(refs, Does.Contain(("ui", "check")));
            Assert.That(refs, Does.Contain(("ui", "slider-bg")));
            Assert.That(refs, Does.Contain(("ui", "dropdown-bg")));
            Assert.That(refs, Does.Contain(("ui", "scroll-bg")));
            Assert.That(refs, Does.Contain(("ui", "input-bg")));
        }

        [Test]
        public void Scan_ignores_Image_sprite_without_colon()
        {
            var path = $"{TestRoot}/bare_path.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Screen name='S_bare_path'>
                      <Image sprite='ui/dialog-frame'/>
                      <Image sprite='ui:atlas-form'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            // Bare path 'ui/dialog-frame' has no colon and is Resources.Load — must NOT be collected.
            Assert.IsFalse(refs.Contains(("ui", "dialog-frame")),
                "Bare path (no colon) is a Resources.Load ref, must not be collected");
            // Sibling colon form must still be collected.
            Assert.That(refs, Does.Contain(("ui", "atlas-form")));
        }

        [Test]
        public void Scan_picks_up_template_param_driven_sprite_full_placeholder()
        {
            var path = $"{TestRoot}/tpl_sprite_full.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Template name='Themed'>
                      <Param name='bg'/>
                      <Image sprite='{{bg}}'/>
                    </Template>
                    <Screen name='S_tpl_sprite_full'>
                      <Themed bg='ui:dialog'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("ui", "dialog")));
        }

        [Test]
        public void Scan_picks_up_template_param_driven_sprite_partial_placeholder()
        {
            var path = $"{TestRoot}/tpl_sprite_partial.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Template name='Themed'>
                      <Param name='kind'/>
                      <Image sprite='ui:{{kind}}'/>
                    </Template>
                    <Screen name='S_tpl_sprite_partial'>
                      <Themed kind='panel-bg'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("ui", "panel-bg")));
        }

        [Test]
        public void Scan_logs_warning_on_unanalyzable_sprite_substitution()
        {
            var path = $"{TestRoot}/tpl_sprite_unanalyzable.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Template name='X'>
                      <Param name='a'/>
                      <Param name='b'/>
                      <Image sprite='{{a}}:{{b}}'/>
                    </Template>
                    <Screen name='S_tpl_sprite_unanalyzable'>
                      <X a='ui' b='bell'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            LogAssert.Expect(LogType.Warning,
                new System.Text.RegularExpressions.Regex("non-trivial substitution|cannot analyze"));
            SpriteAtlasSyncer.ScanXmlReferences();
        }

#if PROMPTUGUI_HAS_ASEPRITE
        [Test]
        public void EnumerateSpriteSources_picks_up_single_frame_animatedsprite_aseprite()
        {
            // AnimatedSprite is Aseprite's default Import Mode. Main asset is t:Sprite,
            // NOT t:Texture2D, so the union filter (MF-D1) is what makes this work.
            var folder = $"{TestRoot}/aseprite_animated";
            AssetDatabase.CreateFolder(TestRoot, "aseprite_animated");
            var srcAseprite = "Packages/com.heerozh.promptugui/Tests/EditMode/Editor/Fixtures/aseprite/single_animated.aseprite";
            Assume.That(File.Exists(srcAseprite), $"Fixture missing: {srcAseprite}");
            var destAseprite = $"{folder}/single.aseprite";
            AssetDatabase.CopyAsset(srcAseprite, destAseprite);

            var entries = SpriteAtlasSyncer.EnumerateSpriteSources(folder);
            var keys = new List<string>();
            foreach (var (k, _) in entries) keys.Add(k);
            Assert.That(keys, Does.Contain("single"));
        }

        [Test]
        public void EnumerateSpriteSources_picks_up_single_frame_spritesheet_aseprite()
        {
            var folder = $"{TestRoot}/aseprite_sheet";
            AssetDatabase.CreateFolder(TestRoot, "aseprite_sheet");
            var srcAseprite = "Packages/com.heerozh.promptugui/Tests/EditMode/Editor/Fixtures/aseprite/single_sheet.aseprite";
            Assume.That(File.Exists(srcAseprite), $"Fixture missing: {srcAseprite}");
            var destAseprite = $"{folder}/single.aseprite";
            AssetDatabase.CopyAsset(srcAseprite, destAseprite);

            var entries = SpriteAtlasSyncer.EnumerateSpriteSources(folder);
            var keys = new List<string>();
            foreach (var (k, _) in entries) keys.Add(k);
            Assert.That(keys, Does.Contain("single"),
                "SpriteSheet-mode 1-sprite Aseprite must be enumerated");
            // Dedupe assertion: SpriteSheet mode hits BOTH t:Texture2D and t:Sprite.
            // Union HashSet should fold them into one entry.
            Assert.AreEqual(1, keys.Count,
                "Expected exactly one entry; got: " + string.Join(",", keys));
        }

        [Test]
        public void EnumerateSpriteSources_skips_multi_sprite_aseprite_with_log_error()
        {
            var folder = $"{TestRoot}/aseprite_multi";
            AssetDatabase.CreateFolder(TestRoot, "aseprite_multi");
            var srcAseprite = "Packages/com.heerozh.promptugui/Tests/EditMode/Editor/Fixtures/aseprite/multi.aseprite";
            Assume.That(File.Exists(srcAseprite), $"Fixture missing: {srcAseprite}");
            var destAseprite = $"{folder}/multi.aseprite";
            AssetDatabase.CopyAsset(srcAseprite, destAseprite);

            LogAssert.Expect(LogType.Error,
                new System.Text.RegularExpressions.Regex("produces .* sprites; SpriteSet requires exactly 1"));

            var entries = SpriteAtlasSyncer.EnumerateSpriteSources(folder);
            var keys = new List<string>();
            foreach (var (k, _) in entries) keys.Add(k);
            Assert.That(keys, Does.Not.Contain("multi"));
        }
#endif

#if PROMPTUGUI_HAS_ASEPRITE
        [Test]
        public void FindFirstTexture_skips_aseprite_assets()
        {
            // Repro for NRE: AsepriteImporterEditor isn't designed to be hosted inside
            // SpriteSetEditor's embedded inspector. FindFirstTexture must skip Aseprite
            // assets even though their main asset is t:Texture2D (SpriteSheet mode).
            var folder = $"{TestRoot}/find_first_skips_aseprite";
            AssetDatabase.CreateFolder(TestRoot, "find_first_skips_aseprite");
            var srcAseprite = "Packages/com.heerozh.promptugui/Tests/EditMode/Editor/Fixtures/aseprite/single_sheet.aseprite";
            Assume.That(File.Exists(srcAseprite), $"Fixture missing: {srcAseprite}");
            // Aseprite at "a.aseprite" alphabetically wins over PNG at "b.png" with
            // ordinal sort, so without the importer-type filter the result would be
            // the Aseprite path — which then causes AsepriteImporterEditor NRE when
            // hosted by SpriteSetEditor.
            AssetDatabase.CopyAsset(srcAseprite, $"{folder}/a.aseprite");
            var pngPath = $"{folder}/b.png";
            File.WriteAllBytes(pngPath, MakeBlankPng());
            ImportAsSprite(pngPath);

            var first = SpriteAtlasSyncer.FindFirstTexture(folder);

            Assert.AreEqual(pngPath, first,
                "FindFirstTexture must return the PNG (TextureImporter), not the alphabetically-prior Aseprite.");
        }
#endif

        [Test]
        public void FindFirstTexture_returns_alphabetically_first_texture_importer()
        {
            var folder = $"{TestRoot}/find_first_sort";
            AssetDatabase.CreateFolder(TestRoot, "find_first_sort");
            var c = $"{folder}/c.png";
            var a = $"{folder}/a.png";
            var b = $"{folder}/b.png";
            File.WriteAllBytes(c, MakeBlankPng()); ImportAsSprite(c);
            File.WriteAllBytes(a, MakeBlankPng()); ImportAsSprite(a);
            File.WriteAllBytes(b, MakeBlankPng()); ImportAsSprite(b);

            var first = SpriteAtlasSyncer.FindFirstTexture(folder);

            Assert.AreEqual(a, first);
        }

        private string MakeFolder(string name)
        {
            AssetDatabase.CreateFolder(TestRoot, name);
            return $"{TestRoot}/{name}";
        }

        private void WriteXml(string fileName, string innerXml)
        {
            var path = $"{TestRoot}/{fileName}";
            File.WriteAllText(path,
                "<?xml version='1.0'?><PromptUGUI version='1'>" +
                "<Screen name='S_" + Path.GetFileNameWithoutExtension(fileName) + "'>" +
                innerXml + "</Screen></PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);
        }

        [Test]
        public void Scan_picks_up_Progress_sprite_attributes()
        {
            var path = $"{TestRoot}/progress_sprites.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Screen name='S_progress_sprites'>
                      <Progress fill='ui:bar-fill' bg='ui:bar-bg' frame='ui:bar-frame' mask='ui:bar-mask'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("ui", "bar-fill")));
            Assert.That(refs, Does.Contain(("ui", "bar-bg")));
            Assert.That(refs, Does.Contain(("ui", "bar-frame")));
            Assert.That(refs, Does.Contain(("ui", "bar-mask")));
        }

        [Test]
        public void Scan_picks_up_Progress_sprite_variant_overrides()
        {
            var path = $"{TestRoot}/progress_variants.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Screen name='S_progress_variants'>
                      <Progress fill='ui:fill-light' fill.dark='ui:fill-dark'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("ui", "fill-light")));
            Assert.That(refs, Does.Contain(("ui", "fill-dark")));
        }

        [Test]
        public void Scan_picks_up_template_param_driven_Progress_fill()
        {
            var path = $"{TestRoot}/tpl_progress_fill.ui.xml";
            File.WriteAllText(path,
                @"<?xml version='1.0'?><PromptUGUI version='1'>
                    <Template name='ThemedBar'>
                      <Param name='bar'/>
                      <Progress fill='{{bar}}'/>
                    </Template>
                    <Screen name='S_tpl_progress_fill'>
                      <ThemedBar bar='ui:fill-themed'/>
                    </Screen>
                  </PromptUGUI>");
            AssetDatabase.ImportAsset(path);
            _toCleanup.Add(path);

            var refs = SpriteAtlasSyncer.ScanXmlReferences();
            Assert.That(refs, Does.Contain(("ui", "fill-themed")));
        }

        private byte[] MakeBlankPng()
        {
            var t = new Texture2D(1, 1);
            t.SetPixel(0, 0, Color.white);
            t.Apply();
            var bytes = t.EncodeToPNG();
            UnityEngine.Object.DestroyImmediate(t);
            return bytes;
        }

        private byte[] MakeBlankJpg()
        {
            var t = new Texture2D(1, 1);
            t.SetPixel(0, 0, Color.white);
            t.Apply();
            var bytes = t.EncodeToJPG();
            UnityEngine.Object.DestroyImmediate(t);
            return bytes;
        }
    }
}
