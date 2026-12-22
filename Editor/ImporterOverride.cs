using UnityEditor;
using UnityEditor.AssetImporters;

namespace PromptUGUI.Editor
{
    internal static class ImporterOverride
    {
        /// <summary>
        /// <see cref="AssetDatabase.SetImporterOverride{T}"/>, then writes the .meta again.
        ///
        /// <para>The override alone only adds an <c>importerOverride:</c> block: the body stays the native
        /// importer's (<c>TextScriptImporter:</c> / <c>LocalizationImporter:</c>). Unity 7 reads that body
        /// as a version 1 ScriptedImporter and warns on every import of the file; reimporting never helps,
        /// it does not write the .meta. The warning from the SetImporterOverride call itself remains, once
        /// per new file.</para>
        /// </summary>
        internal static void Set<T>(string path) where T : ScriptedImporter
        {
            AssetDatabase.SetImporterOverride<T>(path);
            if (AssetImporter.GetAtPath(path) is not T importer) return;
            EditorUtility.SetDirty(importer);
            importer.SaveAndReimport();
        }
    }
}
