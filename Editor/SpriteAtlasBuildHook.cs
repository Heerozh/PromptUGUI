using PromptUGUI.Application;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace PromptUGUI.Editor
{
    public sealed class SpriteAtlasBuildHook : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            var sets = new System.Collections.Generic.List<SpriteSet>();
            foreach (var s in SpriteAtlasSyncer.FindAllSpriteSets()) sets.Add(s);
            if (sets.Count == 0) return;
            Debug.Log($"[PromptUGUI] Pre-build syncing {sets.Count} SpriteSet(s)");
            SpriteAtlasSyncer.SyncAll(sets);

            // The inline TMP sprite asset ships too: rebuild it from what the sets say now, so a
            // switch or inlineNames edited without a sync does not ship the previous table. A
            // set in error (bad inline name, name clash) stops the build instead of shipping a
            // table that no longer matches it.
            InlineSpriteAssetBuilder.RegenerateFromProject(out var failed);
            if (failed)
                throw new BuildFailedException(
                    "[PromptUGUI] the inline sprite asset could not be rebuilt — see the [InlineSprite] " +
                    "error above.");
        }
    }
}
