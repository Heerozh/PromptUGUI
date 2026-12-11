using PromptUGUI.Application;
using UnityEditor;
using UnityEngine;

namespace PromptUGUI.Editor
{
    public static class SpriteAtlasMenu
    {
        [MenuItem("Tools/PromptUGUI/Sprite/Sync Atlases (All Sets)")]
        public static void SyncAll()
        {
            var sets = new System.Collections.Generic.List<SpriteSet>();
            foreach (var s in SpriteAtlasSyncer.FindAllSpriteSets()) sets.Add(s);
            if (sets.Count == 0)
            {
                Debug.Log("[PromptUGUI] No SpriteSet assets found");
                return;
            }
            SpriteAtlasSyncer.SyncAll(sets);
            InlineSpriteAssetBuilder.RegenerateFromProject();
            UI.HotReload.NotifySpriteAssetsChanged();
            Debug.Log($"[PromptUGUI] Synced {sets.Count} SpriteSet(s)");
        }

        [MenuItem("Tools/PromptUGUI/Sprite/Sync Atlases (Selected Set)")]
        public static void SyncSelected()
        {
            var picked = new System.Collections.Generic.List<SpriteSet>();
            foreach (var o in Selection.objects)
                if (o is SpriteSet s) picked.Add(s);
            if (picked.Count == 0)
            {
                Debug.LogWarning("[PromptUGUI] No SpriteSet selected");
                return;
            }
            SpriteAtlasSyncer.SyncAll(picked);
            InlineSpriteAssetBuilder.RegenerateFromProject();
            UI.HotReload.NotifySpriteAssetsChanged();
        }

        [MenuItem("Tools/PromptUGUI/Sprite/Sync Atlases (Selected Set)", true)]
        public static bool SyncSelectedValidate()
        {
            foreach (var o in Selection.objects)
                if (o is SpriteSet) return true;
            return false;
        }

        /// <summary>Converts every SpriteSet's V1 atlas to V2 after asking; see
        /// <see cref="SpriteAtlasSyncer.UpgradeAtlasesToV2"/>, which is also the entry point for a
        /// script (it does not ask).</summary>
        [MenuItem("Tools/PromptUGUI/Sprite/Upgrade Atlases to V2")]
        public static void UpgradeAtlasesToV2()
        {
            var legacy = SetsWithLegacyAtlas();
            if (legacy.Count == 0)
            {
                Debug.Log("[PromptUGUI] No SpriteSet has a Sprite Atlas V1 file");
                return;
            }
            if (!ConfirmUpgrade(legacy.Count)) return;
            var n = SpriteAtlasSyncer.UpgradeAtlasesToV2(legacy);
            Debug.Log($"[PromptUGUI] Upgraded {n} atlas(es) of {legacy.Count} SpriteSet(s) to V2");
        }

        private static System.Collections.Generic.List<SpriteSet> SetsWithLegacyAtlas()
        {
            var legacy = new System.Collections.Generic.List<SpriteSet>();
            foreach (var s in SpriteAtlasSyncer.FindAllSpriteSets())
                if (SpriteAtlasSyncer.IsLegacyAtlas(s.Atlas)) legacy.Add(s);
            return legacy;
        }

        internal static bool ConfirmUpgrade(int count)
        {
            var message =
                $"Convert {count} Sprite Atlas V1 file(s) (.spriteatlas) to V2 (.spriteatlasv2)?\n\n" +
                "Each atlas keeps its GUID, packing list and settings, and its SpriteSet is pointed " +
                "at the result. Any other asset that references the atlas directly has to be pointed " +
                "at it again.\n\n" +
                "Unity cannot convert a V2 atlas back: commit or back up first.";
            if (!SpriteAtlasSyncer.ProjectUsesAtlasV2)
                message +=
                    "\n\nThis project's Sprite Packer mode is not a V2 one, so the converted atlases " +
                    "stay unpacked in the editor until it is (Project Settings › Editor › Sprite " +
                    "Atlas › Mode).";
            return EditorUtility.DisplayDialog("Upgrade Atlases to V2", message, "Upgrade", "Cancel");
        }
    }
}
